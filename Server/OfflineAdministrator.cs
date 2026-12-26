using System.Security.Cryptography;

namespace SecureVideo.Server;

internal sealed class OfflineAdministrator
{
    private readonly Vault vault = new();

    internal sealed record Operator(Guid Id, bool IsProgrammer);
    internal sealed record ManagedAccount(string Account, bool IsAdministrator, bool Enabled)
    {
        public string Label => $"{Account}（{(IsAdministrator ? "管理员" : "成员")}，{(Enabled ? "启用" : "停用")}）";
    }

    public Operator Login(string account, string password)
    {
        if (!vault.Exists) throw new InvalidOperationException("此电脑没有授权库。成员请导入离线授权。");
        string name = Protocol.Account(account);
        return vault.Use(state =>
        {
            if (!state.Users.TryGetValue(name, out var user) || !user.IsAdministrator ||
                !user.Enabled || !Protocol.CheckPassword(password, user.Salt, user.PasswordHash))
                throw new UnauthorizedAccessException("管理员或程序员账号、密码不正确。");
            if (name == Protocol.Account("刘建锋") && user.CreatedBy is null &&
                !state.Users.Values.Any(existing => existing.IsProgrammer))
            {
                user = user with { IsProgrammer = true };
                state.Users[name] = user;
                return (new Operator(user.Id, true), true);
            }
            return (new Operator(user.Id, user.IsProgrammer), false);
        }, write: true, shouldSave: result => result.Item2).Item1;
    }

    public void Create(Guid actor, string account, string password, bool asAdministrator)
    {
        if (!Admin.ValidAccount(account) || password.Length is < Protocol.MinimumPasswordLength or > Protocol.MaximumPasswordLength)
            throw new ArgumentException("请输入有效账号和 3–256 字符的密码。");
        var salt = RandomNumberGenerator.GetBytes(16);
        var user = new User(Guid.NewGuid(), salt, Protocol.Password(password, salt), DateTimeOffset.MaxValue,
            20, true, [], [], asAdministrator, CreatedBy: actor);
        vault.Use(state =>
        {
            var current = RequireOperator(state, actor);
            if (asAdministrator && !current.IsProgrammer) throw new UnauthorizedAccessException("只有程序员可以创建管理员。");
            if (!state.Users.TryAdd(Protocol.Account(account), user)) throw new ArgumentException("账号已存在。");
            return true;
        }, write: true);
    }

    public ManagedAccount[] Accounts(Guid actor) => vault.Use(state =>
    {
        var current = RequireOperator(state, actor);
        return state.Users.Where(pair => CanManage(current, pair.Value))
            .OrderBy(pair => pair.Key).Select(pair => new ManagedAccount(pair.Key, pair.Value.IsAdministrator, pair.Value.Enabled)).ToArray();
    });

    public void SetEnabled(Guid actor, string account, bool enabled) => vault.Use(state =>
    {
        var current = RequireOperator(state, actor);
        var name = Protocol.Account(account);
        if (!state.Users.TryGetValue(name, out var target) || !CanManage(current, target))
            throw new UnauthorizedAccessException("此账号不在你的管理范围内。");
        state.Users[name] = target with { Enabled = enabled };
        return true;
    }, write: true);

    private static bool CanManage(User actor, User target) =>
        !target.IsProgrammer && (actor.IsProgrammer || !target.IsAdministrator && target.CreatedBy == actor.Id);

    public (byte[] Key, string Author) Open(Guid administrator, Guid video) =>
        vault.Use(state => (OwnerKey(state, administrator, video).ToArray(), Author(state, video)));

    public void CommitVideo(Guid administrator, Guid id, byte[] key, string staging, string destination)
    {
        vault.Use(state =>
        {
            RequireOperator(state, administrator);
            state.Media.Add(id, key.ToArray());
            state.MediaOwners.Add(id, administrator);
            return true;
        }, write: true);
        try { File.Move(staging, destination); }
        catch
        {
            vault.Use(state =>
            {
                if (state.Media.Remove(id, out var removed)) CryptographicOperations.ZeroMemory(removed);
                state.MediaOwners.Remove(id);
                return true;
            }, write: true);
            throw;
        }
    }

    public byte[] Issue(Guid administrator, string member, IEnumerable<Guid> videos, int days, string expectedIssuer,
        RSA device) =>
        vault.Use(state =>
        {
            var actor = RequireOperator(state, administrator);
            string account = Protocol.Account(member);
            if (!state.Users.TryGetValue(account, out var recipient) || recipient.IsAdministrator ||
                !recipient.Enabled || !CanManage(actor, recipient))
                throw new UnauthorizedAccessException("请选择你有权管理且已启用的普通成员。");
            var keys = new Dictionary<Guid, OfflineVideoAccess>();
            foreach (Guid id in videos.Distinct())
            {
                var owner = state.MediaOwners.GetValueOrDefault(id);
                if (!actor.IsProgrammer && owner != administrator)
                    throw new UnauthorizedAccessException("管理员只能授权自己加密的视频。");
                keys.Add(id, new(OwnerKey(state, administrator, id), Author(state, id)));
            }
            using var issuer = RSA.Create();
            issuer.ImportPkcs8PrivateKey(state.SigningKey, out _);
            if (!string.IsNullOrWhiteSpace(expectedIssuer))
            {
                using var expected = RSA.Create();
                expected.ImportFromPem(expectedIssuer);
                if (!expected.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(issuer.ExportSubjectPublicKeyInfo()))
                    throw new InvalidOperationException("此授权库与播放器的发行方公钥不匹配。");
            }
            return OfflineLicense.Issue(keys, account, days, issuer, device, DateTimeOffset.UtcNow);
        });

    private static byte[] OwnerKey(VaultData state, Guid administrator, Guid video)
    {
        var actor = RequireOperator(state, administrator);
        if ((!actor.IsProgrammer && state.MediaOwners.GetValueOrDefault(video) != administrator) ||
            !state.Media.TryGetValue(video, out var key))
            throw new UnauthorizedAccessException("只能操作由当前管理员加密并登记的视频。");
        return key;
    }

    private static string Author(VaultData state, Guid video)
    {
        var owner = state.MediaOwners.GetValueOrDefault(video);
        return state.Users.FirstOrDefault(pair => pair.Value.Id == owner).Key ?? "旧视频（加密者未登记）";
    }

    private static User RequireOperator(VaultData state, Guid id) =>
        state.Users.Values.FirstOrDefault(user => user.Id == id && user.IsAdministrator && user.Enabled)
        ?? throw new UnauthorizedAccessException("管理权限不可用。");
}
