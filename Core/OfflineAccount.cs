using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SecureVideo;

public static class OfflineTerm
{
    // Zero days without an explicit deadline means permanent.
    public static DateTimeOffset End(DateTimeOffset now, int days, DateTimeOffset? end)
    {
        if (end != null)
        {
            if (days != 0 || end <= now || end > now.AddDays(3650))
                throw new ArgumentException("请在未来 3650 天内选择有效的截止日期。");
            return end.Value;
        }
        if (days is < 0 or > 3650) throw new ArgumentException("有效天数须为 1–3650 天，或选择永久。");
        return days == 0 ? DateTimeOffset.MaxValue : now.AddDays(days);
    }

    public static string Describe(DateTimeOffset expires) => expires == DateTimeOffset.MaxValue
        ? "永久有效" : $"有效至 {expires.ToLocalTime():yyyy-MM-dd HH:mm}";
}

internal sealed record MemberAccess(Guid Id, string Member, string Author, DateTimeOffset Issued, int Days,
    DateTimeOffset? End, byte[]? Library, Dictionary<Guid, byte[]> Videos,
    Dictionary<Guid, DateTimeOffset>? VideoExpirations = null)
{
    internal void Clear()
    {
        if (Library != null) CryptographicOperations.ZeroMemory(Library);
        foreach (var key in Videos.Values) CryptographicOperations.ZeroMemory(key);
    }
}

public sealed class OfflineMember : IDisposable
{
    private readonly MemberAccess access;
    private readonly OfflineAccountStore store;
    private string? portableCode;
    private DateOnly last;
    private bool disposed;
    internal OfflineMember(MemberAccess access, OfflineAccountStore store, DateOnly first, DateOnly today, string code)
    {
        this.access = access;
        this.store = store;
        if (access.End.HasValue || access.Days == 0) portableCode = code;
        last = today;
        Expires = access.End ?? (access.Days == 0 ? DateTimeOffset.MaxValue :
            new DateTimeOffset(first.AddDays(access.Days).ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)));
        CheckDate();
    }

    public DateTimeOffset Expires { get; }
    public string Name => access.Member;
    public string Remaining => Expires == DateTimeOffset.MaxValue ? "永久有效" :
        $"剩余 {Math.Max(0, (Expires.LocalDateTime.AddTicks(-1).Date - store.Now.Date).Days + 1)} 天";

    public string ExportForPhone()
    {
        lock (this)
        {
            CheckDate();
            return portableCode ?? throw new InvalidOperationException(
                "此账号按每台设备首次登录日期计时。请管理员签发固定截止日期的账号，以便电脑和手机同时到期。");
        }
    }

    internal MemberAccess CopyForPhone()
    {
        lock (this)
        {
            CheckDate();
            return access with
            {
                Library = access.Library?.ToArray(),
                Videos = access.Videos.ToDictionary(item => item.Key, item => item.Value.ToArray()),
                VideoExpirations = access.VideoExpirations == null ? null : new(access.VideoExpirations)
            };
        }
    }

    public void CheckDate()
    {
        lock (this)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var now = store.Now;
            var today = DateOnly.FromDateTime(now.Date);
            if (today < last) throw new InvalidOperationException(OfflineAccountStore.ClockError);
            if (today > last)
            {
                store.Record(access.Id, today, false);
                last = today;
            }
            if (now >= Expires) throw new InvalidOperationException("账号已到期，请联系管理员续期。");
        }
    }

    internal (byte[] Key, DateTimeOffset Expires, string Author) Open(Guid id)
    {
        lock (this)
        {
            CheckDate();
            var deadline = Expires;
            if (access.VideoExpirations?.TryGetValue(id, out var videoExpiry) == true && videoExpiry < deadline)
                deadline = videoExpiry;
            if (store.Now >= deadline) throw new UnauthorizedAccessException("该视频的授权已到期。");
            byte[] key = access.Videos.TryGetValue(id, out var saved) ? saved.ToArray() :
                access.Library != null ? OfflineAccountStore.VideoKey(access.Library, id) :
                throw new UnauthorizedAccessException("该账号未获此视频的播放权限。");
            return (key, deadline, access.Author);
        }
    }

    public void Dispose()
    {
        lock (this) { disposed = true; portableCode = null; access.Clear(); }
    }
}

public sealed record RememberedAccount(string Name, string Account, bool IsAdministrator = false, bool Hidden = false)
{
    public string Label => Name;
}

public sealed class OfflineAccountStore
{
    private readonly string directory;
    private readonly string issuer;
    private readonly Func<RSA> openDevice;
    private readonly Func<DateTimeOffset> clock;
    internal DateTimeOffset Now => clock();
    internal const string ClockError = "系统日期早于上次使用日期，请校准后重试。";
    private const string Prefix = "SV1-";
    private const string PhonePrefix = "SV2-";
    public const int MaxLength = 1000000;
    private const string Invalid = "离线账号无效或不完整，请重新复制。";
    private readonly object historyGate = new();
    private string History => Path.Combine(directory, "account-history.json");
    private string Saved => Path.Combine(directory, "member.saved");

    internal OfflineAccountStore(string directory, string issuer, Func<RSA> openDevice,
        Func<DateTimeOffset>? clock = null)
    {
        this.directory = directory;
        this.issuer = issuer;
        this.openDevice = openDevice;
        this.clock = clock ?? (() => DateTimeOffset.Now);
    }

    public static bool IsCode(string input)
    {
        return input.Length > 100 && HasCodePrefix(input);
    }

    private static bool HasCodePrefix(string input)
    {
        int offset = 0;
        while (offset < input.Length && IsSpacing(input[offset])) offset++;
        return input.AsSpan(offset).StartsWith(Prefix, StringComparison.Ordinal) ||
            input.AsSpan(offset).StartsWith(PhonePrefix, StringComparison.Ordinal);
    }

    private static bool IsSpacing(char c) => char.IsWhiteSpace(c) || c is '\u200B' or '\uFEFF';

    public static string ReadTextCode(Stream source)
    {
        // Bound the input even when the document provider cannot report its length.
        const int extraCharacters = 4096;
        using var reader = new StreamReader(source, new UTF8Encoding(false, true), true, leaveOpen: true);
        var buffer = new char[MaxLength + extraCharacters + 1];
        string code;
        try
        {
            int length = reader.ReadBlock(buffer, 0, buffer.Length);
            if (length == buffer.Length) throw new InvalidDataException("账号文本太长。");
            code = string.Concat(new string(buffer, 0, length).Where(c => !IsSpacing(c)));
        }
        catch (DecoderFallbackException error)
        {
            throw new InvalidDataException("无法读取账号文本，请使用电脑导出的 TXT 文件。", error);
        }
        if (!IsCode(code) || code.Length > MaxLength) throw new InvalidDataException(Invalid);
        return code;
    }

    public string? InstalledCode(string name) => GetAccountRecords()
        .FirstOrDefault(a => !a.IsAdministrator && Protocol.Account(a.Name) == Protocol.Account(name) && IsCode(a.Account))?.Account;
    internal static byte[] VideoKey(byte[] library, Guid video) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, library, 32, video.ToByteArray(), "SecureVideo/library/video/v1"u8.ToArray());

    // Domain separation keeps account credentials independent of the login verifier.
    private static byte[] Derive(byte[] verifier, byte[] nonce) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, verifier, 64, nonce, "SecureVideo/account/v1"u8.ToArray());

    internal static string Issue(MemberAccess access, byte[] salt, byte[] verifier, RSA signer)
    {
        OfflineTerm.End(access.Issued, access.Days, access.End);
        if (salt.Length != 16) throw new InvalidDataException("成员的密码记录无效。");
        var plain = JsonSerializer.SerializeToUtf8Bytes(access);
        using var aes = Aes.Create();
        var material = Derive(verifier, aes.IV);
        try
        {
            aes.Key = material[..32];
            // Verify the issuer signature and the password MAC before decrypting on both platforms.
            bool hasVideoDeadlines = access.VideoExpirations != null;
            byte[] body = [.. (hasVideoDeadlines ? "SVA2"u8 : "SVA1"u8), .. salt, .. aes.IV, .. aes.EncryptCbc(plain, aes.IV)];
            byte[] payload = [.. body, .. HMACSHA256.HashData(material.AsSpan(32), body)];
            var signature = signer.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            var code = (hasVideoDeadlines ? PhonePrefix : Prefix) + Convert.ToBase64String([.. payload, .. signature]);
            if (code.Length > MaxLength) throw new InvalidOperationException("旧视频过多，请改为选择部分视频。");
            return code;
        }
        finally { CryptographicOperations.ZeroMemory(material); CryptographicOperations.ZeroMemory(plain); }
    }

    public OfflineMember Login(string code, string password, bool remember = false)
    {
        if (string.IsNullOrEmpty(password) || password.Length > Protocol.MaximumPasswordLength)
            throw new UnauthorizedAccessException("请输入成员密码。");
        code = code.Trim();
        if (code.Length <= 100 && !HasCodePrefix(code))
            code = InstalledCode(code) ?? throw new InvalidDataException("此设备还没有该账号的离线权限。首次登录请导入账号 TXT 或粘贴完整离线账号。");
        if (IsCode(code)) code = string.Concat(code.Where(c => !IsSpacing(c)));
        var access = ReadAccess(code, password);
        try
        {
            var today = DateOnly.FromDateTime(Now.Date);
            if (today < DateOnly.FromDateTime(access.Issued.LocalDateTime))
                throw new InvalidOperationException("系统日期早于账号签发日期，请校准后重试。");
            var first = Record(access.Id, today, true);
            var member = new OfflineMember(access, this, first, today, code);
            if (remember) Remember(new(member.Name, code));
            return member;
        }
        catch { access.Clear(); throw; }
    }

    private sealed record SavedLogin(string Code, byte[] Wrapped);

    public IReadOnlyList<RememberedAccount> GetRememberedAccounts() =>
        GetAccountRecords().Where(account => !account.Hidden).ToArray();

    private IReadOnlyList<RememberedAccount> GetAccountRecords()
    {
        lock (historyGate)
        {
            var accounts = ReadHistory();
            if (!File.Exists(Saved)) return accounts;
            try
            {
                var old = JsonSerializer.Deserialize<SavedLogin>(File.ReadAllBytes(Saved));
                if (old is { Code: not null, Wrapped: not null })
                {
                    using var device = openDevice();
                    var material = device.Decrypt(old.Wrapped, RSAEncryptionPadding.OaepSHA256);
                    try
                    {
                        var access = ReadAccess(old.Code, null, material);
                        try
                        {
                            if (!accounts.Any(account => !account.IsAdministrator && account.Name == access.Member))
                            {
                                accounts.Add(new(access.Member, old.Code));
                                SaveHistory(accounts);
                            }
                        }
                        finally { access.Clear(); }
                    }
                    finally { CryptographicOperations.ZeroMemory(material); }
                }
            }
            catch (Exception failure) when (failure is CryptographicException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                // A legacy entry that cannot be read cannot be migrated.
            }
            File.Delete(Saved);
            return accounts;
        }
    }

    public void RememberAdministrator(string name)
    {
        name = Protocol.Account(name);
        Remember(new(name, name, true));
    }

    public void RememberLocalMember(string name) => Remember(new(name, name));

    public void HideRememberedAccount(string name) => UpdateHistory(accounts =>
    {
        for (int index = 0; index < accounts.Count; index++)
            if (accounts[index].Name == name) accounts[index] = accounts[index] with { Hidden = true };
    });

    private List<RememberedAccount> ReadHistory()
    {
        try
        {
            return JsonSerializer.Deserialize<List<RememberedAccount>>(File.ReadAllBytes(History))?
                .Where(account => account is { Name.Length: > 0 and <= 100, Account.Length: > 0 and <= MaxLength })
                .ToList() ?? [];
        }
        catch (Exception failure) when (failure is FileNotFoundException or DirectoryNotFoundException or JsonException)
        { return []; }
    }

    private void SaveHistory(List<RememberedAccount> accounts)
    {
        Directory.CreateDirectory(directory);
        OfflineLicenseStore.WriteFile(History, JsonSerializer.SerializeToUtf8Bytes(accounts));
    }

    private void Remember(RememberedAccount account) => UpdateHistory(accounts =>
    {
        // A short name and its installed signed account share one recent list entry.
        if (!account.IsAdministrator && !IsCode(account.Account))
        {
            var installed = accounts.FirstOrDefault(previous => !previous.IsAdministrator &&
                previous.Name == account.Name && IsCode(previous.Account));
            if (installed != null) account = installed with { Hidden = false };
        }
        accounts.RemoveAll(previous => previous.Name == account.Name &&
            previous.IsAdministrator == account.IsAdministrator);
        accounts.Insert(0, account);
    });

    private void UpdateHistory(Action<List<RememberedAccount>> update)
    {
        lock (historyGate)
        {
            Directory.CreateDirectory(directory);
            using var gate = new FileStream(History + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var accounts = GetAccountRecords().ToList();
            update(accounts);
            SaveHistory(accounts);
        }
    }

    private MemberAccess ReadAccess(string code, string? password, byte[]? restored = null)
    {
        if (!IsCode(code) || code.Length > MaxLength) throw new InvalidDataException(Invalid);
        if (string.IsNullOrWhiteSpace(issuer)) throw new InvalidOperationException("请使用管理员提供的播放器安装包。");
        using var signer = RSA.Create();
        signer.ImportFromPem(issuer);
        byte[] bytes;
        try { bytes = Convert.FromBase64String(code[Prefix.Length..]); }
        catch (FormatException) { throw new InvalidDataException(Invalid); }
        int size = bytes.Length - signer.KeySize / 8;
        bool phone = code.StartsWith(PhonePrefix, StringComparison.Ordinal);
        if (size <= 68 || !bytes.AsSpan(0, 4).SequenceEqual(phone ? "SVA2"u8 : "SVA1"u8) ||
            !signer.VerifyData(bytes.AsSpan(0, size), bytes.AsSpan(size), HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new InvalidDataException("离线账号签名无效，请确认账号完整且播放器发行方匹配。");

        var iv = bytes[20..36];
        if (restored == null)
        {
            var verifier = Protocol.Password(password!, bytes[4..20]);
            try { restored = Derive(verifier, iv); }
            finally { CryptographicOperations.ZeroMemory(verifier); }
        }
        try
        {
            if (restored.Length != 64) throw new InvalidDataException(Invalid);
            var mac = HMACSHA256.HashData(restored.AsSpan(32), bytes.AsSpan(0, size - 32));
            if (!CryptographicOperations.FixedTimeEquals(mac, bytes.AsSpan(size - 32, 32)))
                throw new UnauthorizedAccessException("成员密码不正确。");
            using var aes = Aes.Create();
            aes.Key = restored[..32];
            var plain = aes.DecryptCbc(bytes.AsSpan(36, size - 68), iv);
            try { return JsonSerializer.Deserialize<MemberAccess>(plain) ?? throw new InvalidDataException(Invalid); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        finally { CryptographicOperations.ZeroMemory(restored); }
    }

    private sealed record Dates(Guid Id, DateOnly First, DateOnly Last);
    internal DateOnly Record(Guid id, DateOnly today, bool allowFirst)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, id.ToString("N") + ".dates");
        using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        using var device = openDevice();
        var dates = new Dates(id, today, today);
        if (File.Exists(path))
        {
            var encoded = File.ReadAllBytes(path);
            int length = encoded.Length - device.KeySize / 8;
            if (length <= 0 || !device.VerifyData(encoded.AsSpan(0, length), encoded.AsSpan(length),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new InvalidDataException("本机激活记录校验失败。");
            dates = JsonSerializer.Deserialize<Dates>(encoded.AsSpan(0, length)) ?? throw new InvalidDataException(Invalid);
            if (dates.Id != id || dates.First > dates.Last || today < dates.Last)
                throw new InvalidOperationException(ClockError);
            if (dates.Last == today) return dates.First;
        }
        else if (!allowFirst) throw new InvalidDataException("找不到本机激活记录，请重新登录。");

        var payload = JsonSerializer.SerializeToUtf8Bytes(dates with { Last = today });
        var signature = device.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        OfflineLicenseStore.WriteFile(path, [.. payload, .. signature]);
        return dates.First;
    }
}
