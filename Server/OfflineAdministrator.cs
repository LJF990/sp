using System.Security.Cryptography;

namespace SecureVideo.Server;

internal sealed class OfflineAdministrator
{
    private readonly Vault vault = new();
    public bool HasLocalVault => vault.Exists;

    internal sealed record Operator(Guid Id, bool IsProgrammer);
    internal sealed record LocalLogin(Guid Id, string Name, bool IsAdministrator, bool IsProgrammer, DateTimeOffset Expires);
    internal sealed record ManagedAccount(string Account, bool IsAdministrator, bool Enabled)
    {
        public string Label => $"{Account}（{(IsAdministrator ? "管理员" : "成员")}，{(Enabled ? "启用" : "停用")}）";
    }

    public Operator Login(string account, string password)
    {
        var local = LoginLocal(account, password, administratorsOnly: true)
            ?? throw new UnauthorizedAccessException("管理员或程序员账号、密码不正确。");
        return new(local.Id, local.IsProgrammer);
    }

    public LocalLogin? LoginLocal(string account, string password, bool administratorsOnly = false)
    {
        if (!vault.Exists) return null;
        string name = Protocol.Account(account);
        return vault.Use(state =>
        {
            if (!state.Users.TryGetValue(name, out var user)) return (null as LocalLogin, false);
            if ((administratorsOnly && !user.IsAdministrator) ||
                !Protocol.CheckPassword(password, user.Salt, user.PasswordHash))
                throw new UnauthorizedAccessException("账号或密码不正确。");
            if (!user.Enabled) throw new UnauthorizedAccessException("此账号已停用。");
            if (!user.IsAdministrator && user.Expires <= DateTimeOffset.UtcNow)
                throw new UnauthorizedAccessException("此账号已到期，请联系管理员续期。");
            if (user.IsAdministrator && name == Protocol.Account("刘建锋") && user.CreatedBy is null &&
                !state.Users.Values.Any(existing => existing.IsProgrammer))
            {
                user = user with { IsProgrammer = true };
                state.Users[name] = user;
                return (new LocalLogin(user.Id, name, true, true, user.Expires), true);
            }
            return (new LocalLogin(user.Id, name, user.IsAdministrator, user.IsProgrammer, user.Expires), false);
        }, write: true, shouldSave: result => result.Item2).Item1;
    }

    public DateTimeOffset CheckLocalMember(LocalLogin login) =>
        vault.Use(state => RequireLocalMember(state, login).Expires);

    public string? FindIssuedAccount(LocalLogin login) =>
        vault.Use(state =>
        {
            RequireLocalMember(state, login);
            return state.IssuedMemberAccounts.GetValueOrDefault(login.Id);
        });

    public (string Code, DateTimeOffset Expires) IssueMemberPhoneAccount(LocalLogin? local, OfflineMember? member,
        string? password, string expectedIssuer)
    {
        if (local == null && member == null) throw new UnauthorizedAccessException("请先登录成员账号。");
        using var source = member == null ? null : new PhoneSource(member.CopyForPhone());
        return vault.Use(state =>
        {
            string name = local?.Name ?? member!.Name;
            if (source != null && source.Access.Member != name)
                throw new UnauthorizedAccessException("离线权限与当前账号不匹配。");
            User user;
            if (local != null)
                user = RequireLocalMember(state, local);
            else if (!state.Users.TryGetValue(name, out user!) || user.IsAdministrator || !user.Enabled ||
                password == null || !Protocol.CheckPassword(password, user.Salt, user.PasswordHash))
                throw new UnauthorizedAccessException("请在原管理电脑输入该成员的账号密码。");

            using var signer = OpenSigner(state, expectedIssuer);
            var now = DateTimeOffset.UtcNow;
            var expires = member != null && member.Expires < user.Expires ? member.Expires : user.Expires;
            if (expires <= now) throw new UnauthorizedAccessException("账号已到期，请联系管理员续期。");
            var videos = source?.Access.Videos ?? new Dictionary<Guid, byte[]>();
            var deadlines = source?.Access.VideoExpirations ?? new Dictionary<Guid, DateTimeOffset>();
            try
            {
                // Extend the export only with videos already available to this authenticated local member.
                foreach (var id in user.Media.Concat(state.MediaOwners.Where(item => item.Value == user.Id)
                    .Select(item => item.Key)).Distinct())
                {
                    if (!state.Media.TryGetValue(id, out var key)) continue;
                    var deadline = LocalVideoDeadline(state, user, id);
                    if (deadline == null || deadline <= now) continue;
                    if (videos.TryGetValue(id, out var existing))
                    {
                        if (!CryptographicOperations.FixedTimeEquals(existing, key)) continue;
                        if (!deadlines.TryGetValue(id, out var original) || original >= deadline) continue;
                    }
                    else videos.Add(id, key.ToArray());
                    if (deadline < expires) deadlines[id] = deadline.Value;
                    else deadlines.Remove(id);
                }
                if (videos.Count == 0 && source?.Access.Library == null)
                    throw new InvalidOperationException("此账号还没有可带到手机的加密视频授权。");
                var access = new MemberAccess(Guid.NewGuid(), name, source?.Access.Author ?? name, now, 0,
                    expires == DateTimeOffset.MaxValue ? null : expires, source?.Access.Library, videos, deadlines);
                return (OfflineAccountStore.Issue(access, user.Salt, user.PasswordHash, signer), expires);
            }
            finally { foreach (var key in videos.Values) CryptographicOperations.ZeroMemory(key); }
        });
    }

    private sealed class PhoneSource(MemberAccess access) : IDisposable
    {
        public MemberAccess Access => access;
        public void Dispose() => access.Clear();
    }

    public (byte[] Key, DateTimeOffset Expires, string Author)? OpenLocalMember(LocalLogin login, Guid video) =>
        vault.Use<(byte[], DateTimeOffset, string)?>(state =>
        {
            var user = RequireLocalMember(state, login);
            var deadline = LocalVideoDeadline(state, user, video);
            return deadline > DateTimeOffset.UtcNow && state.Media.TryGetValue(video, out var key)
                ? (key.ToArray(), deadline.Value, Author(state, video)) : null;
        });

    private static DateTimeOffset? LocalVideoDeadline(VaultData state, User user, Guid video)
    {
        if (state.MediaOwners.GetValueOrDefault(video) == user.Id) return user.Expires;
        if (!user.Media.Contains(video)) return null;
        return user.MediaExpirations?.TryGetValue(video, out var expiry) == true && expiry < user.Expires
            ? expiry : user.Expires;
    }

    private static User RequireLocalMember(VaultData state, LocalLogin login)
    {
        if (!state.Users.TryGetValue(login.Name, out var user) || user.Id != login.Id || !user.Enabled ||
            user.IsAdministrator || user.Expires <= DateTimeOffset.UtcNow)
            throw new UnauthorizedAccessException("本机成员账号已停用、删除或到期。");
        return user;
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

    public void Delete(Guid actor, string account) => vault.Use(state =>
    {
        var current = RequireOperator(state, actor);
        var name = Protocol.Account(account);
        if (!state.Users.TryGetValue(name, out var target) || !CanManage(current, target))
            throw new UnauthorizedAccessException("此账号不在你的管理范围内。");
        if (state.MediaOwners.ContainsValue(target.Id) || state.Users.Values.Any(user => user.CreatedBy == target.Id))
            throw new InvalidOperationException("该账号名下还有视频或成员，暂时只能停用。");
        state.Users.Remove(name);
        state.Libraries.Remove(target.Id);
        state.IssuedMemberAccounts.Remove(target.Id);
        return true;
    }, write: true);

    private static byte[] Library(VaultData state, Guid owner)
    {
        if (!state.Libraries.TryGetValue(owner, out var root))
            state.Libraries.Add(owner, root = RandomNumberGenerator.GetBytes(32));
        return root;
    }

    public byte[] CreateVideoKey(Guid actor, Guid id) => vault.Use(state =>
    {
        RequireOperator(state, actor);
        return OfflineAccountStore.VideoKey(Library(state, actor), id);
    }, write: true);

    public string IssueAccount(Guid actor, string? member, IEnumerable<Guid>? videos, int days,
        DateTimeOffset? end, string expectedIssuer) => vault.Use(state =>
    {
        var current = RequireOperator(state, actor);
        var author = state.Users.Single(x => x.Value.Id == actor).Key;
        // A self-issued code contains playback rights only. The recipient cannot be another operator.
        string name = member == null ? author : Protocol.Account(member);
        if (!state.Users.TryGetValue(name, out var recipient) || !recipient.Enabled ||
            (member != null && (recipient.IsAdministrator || !CanManage(current, recipient))))
            throw new UnauthorizedAccessException("请选择你有权管理且已启用的普通成员。");

        using var signer = OpenSigner(state, expectedIssuer);
        var library = videos == null ? Library(state, actor) : null;
        var selected = videos?.Distinct() ?? state.MediaOwners.Where(x => x.Value == actor).Select(x => x.Key);
        var legacy = new Dictionary<Guid, byte[]>();
        foreach (var id in selected)
        {
            var key = OwnerKey(state, actor, id);
            if (library != null)
            {
                var derived = OfflineAccountStore.VideoKey(library, id);
                try { if (CryptographicOperations.FixedTimeEquals(derived, key)) continue; }
                finally { CryptographicOperations.ZeroMemory(derived); }
            }
            legacy.Add(id, key);
        }
        if (library == null && legacy.Count == 0) throw new ArgumentException("请先选择视频。");
        string code = OfflineAccountStore.Issue(new(Guid.NewGuid(), name, author, DateTimeOffset.UtcNow,
            days, end, library, legacy), recipient.Salt, recipient.PasswordHash, signer);
        if (member != null) state.IssuedMemberAccounts[recipient.Id] = code;
        return code;
    }, write: true);

    private static RSA OpenSigner(VaultData state, string expectedIssuer)
    {
        var issuer = RSA.Create();
        try
        {
            issuer.ImportPkcs8PrivateKey(state.SigningKey, out _);
            if (!string.IsNullOrWhiteSpace(expectedIssuer))
            {
                using var expected = RSA.Create();
                expected.ImportFromPem(expectedIssuer);
                if (!expected.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(issuer.ExportSubjectPublicKeyInfo()))
                    throw new InvalidOperationException("此授权库与播放器的发行方公钥不匹配。");
            }
            return issuer;
        }
        catch { issuer.Dispose(); throw; }
    }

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
        RSA device, DateTimeOffset? end = null) =>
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
            using var issuer = OpenSigner(state, expectedIssuer);
            return OfflineLicense.Issue(keys, account, days, issuer, device, DateTimeOffset.UtcNow, end);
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
