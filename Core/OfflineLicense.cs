using System.Security.Cryptography;
using System.Text.Json;

namespace SecureVideo;

public sealed record OfflineVideoAccess(byte[] Key, string Author);
public sealed record OfflinePermission(Guid Id, string Member, string Device, DateTimeOffset Issued,
    DateTimeOffset Expires, Dictionary<Guid, OfflineVideoAccess> Videos);

public static class OfflineLicense
{
    public const int MaxVideos = 1000;
    public const int MaxBytes = 1024 * 1024;

    public static byte[] Issue(Dictionary<Guid, OfflineVideoAccess> videos, string member, int days, RSA issuer,
        RSA device, DateTimeOffset now, DateTimeOffset? end = null)
    {
        var expires = OfflineTerm.End(now, days, end);
        if (videos.Count is < 1 or > MaxVideos || videos.Any(item => item.Key == Guid.Empty || item.Value.Key.Length != 32))
            throw new ArgumentException("请选择 1–1000 部有效的加密视频。");
        var wrapped = videos.ToDictionary(item => item.Key, item => item.Value with
        {
            Key = device.Encrypt(item.Value.Key, RSAEncryptionPadding.OaepSHA256)
        });
        var permission = new OfflinePermission(Guid.NewGuid(), member, Protocol.Device(device.ExportSubjectPublicKeyInfo()),
            now, expires, wrapped);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(permission);
        try
        {
            return JsonSerializer.SerializeToUtf8Bytes(new SignedGrant(payload,
                issuer.SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pss)));
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    public static OfflinePermission Verify(ReadOnlySpan<byte> file, RSA issuer, DateTimeOffset now)
    {
        if (file.Length is 0 or > MaxBytes) throw new InvalidDataException("离线授权文件大小无效。");
        SignedGrant? signed;
        try { signed = JsonSerializer.Deserialize<SignedGrant>(file); }
        catch (JsonException error) { throw new InvalidDataException("离线授权文件格式无效。", error); }
        if (signed is not { Payload: { Length: > 0 }, Signature: { Length: > 0 } })
            throw new InvalidDataException("离线授权文件格式无效。");
        try
        {
            if (!issuer.VerifyData(signed.Payload, signed.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
                throw new CryptographicException("授权签名无效，请向管理员获取匹配的授权文件。");
            var permission = JsonSerializer.Deserialize<OfflinePermission>(signed.Payload);
            if (permission is null || permission.Id == Guid.Empty ||
                permission.Videos is not { Count: >= 1 and <= MaxVideos } ||
                string.IsNullOrWhiteSpace(permission.Member) || permission.Device is not { Length: 64 } ||
                permission.Videos.Any(item => item.Key == Guid.Empty || item.Value?.Key is not { Length: 256 } ||
                    string.IsNullOrWhiteSpace(item.Value.Author)) ||
                permission.Expires <= permission.Issued ||
                permission.Expires != DateTimeOffset.MaxValue && (permission.Expires - permission.Issued).TotalDays > 3650 ||
                permission.Issued - now > TimeSpan.FromMinutes(5) || now >= permission.Expires)
            {
                if (permission?.Videos is { } videos) Clear(videos);
                throw new InvalidDataException("离线授权已过期、尚未生效或内容无效。");
            }
            return permission;
        }
        finally { CryptographicOperations.ZeroMemory(signed.Payload); }
    }

    public static byte[] Read(Stream source)
    {
        byte[] buffer = new byte[MaxBytes + 1];
        try
        {
            int count = source.ReadAtLeast(buffer, buffer.Length, false);
            if (count is 0 or > MaxBytes) throw new InvalidDataException("离线授权文件大小无效。");
            return buffer[..count];
        }
        finally { CryptographicOperations.ZeroMemory(buffer); }
    }

    public static void Clear(Dictionary<Guid, OfflineVideoAccess> videos)
    {
        foreach (var video in videos.Values)
            if (video?.Key is { } key) CryptographicOperations.ZeroMemory(key);
    }

    public static RSA OpenDeviceRequest(Stream input)
    {
        byte[] bytes = Read(input);
        var device = RSA.Create();
        try
        {
            device.ImportSubjectPublicKeyInfo(bytes, out int read);
            if (read != bytes.Length || device.KeySize != 2048)
                throw new InvalidDataException("设备申请文件无效。");
            return device;
        }
        catch { device.Dispose(); throw; }
    }
}

public sealed class OfflineLicenseStore(string directory, string issuerPublicKey, Func<RSA> openDevice)
{
    public OfflineAccountStore Accounts { get; } = new(directory, issuerPublicKey, openDevice);
    public OfflinePlaybackPassword PlaybackPassword { get; } = new(Path.Combine(directory, "playback-password.dat"));
    private string LastImport => Path.Combine(directory, "last-import.dat");

    private Guid LastImportedId()
    {
        try
        {
            using var stream = File.OpenRead(LastImport);
            if (stream.Length != 16) return Guid.Empty;
            Span<byte> id = stackalloc byte[16];
            stream.ReadExactly(id);
            return new Guid(id);
        }
        catch (Exception error) when (InvalidCopy(error)) { return Guid.Empty; }
    }

    // Imports are private, signed copies. Never persist an external path or a decrypted video key.
    public OfflinePermission? RestoreLast()
    {
        if (!Directory.Exists(directory) || string.IsNullOrWhiteSpace(issuerPublicKey)) return null;
        var last = LastImportedId();
        var files = new DirectoryInfo(directory).EnumerateFiles("*.svlicense")
            .OrderByDescending(file => last != Guid.Empty && file.Name == last.ToString("N") + ".svlicense")
            .ThenByDescending(file => file.LastWriteTimeUtc).ToArray();
        if (files.Length == 0) return null;
        using var issuer = OpenIssuer();
        using var device = openDevice();
        string id = Protocol.Device(device.ExportSubjectPublicKeyInfo());
        foreach (var file in files)
        {
            try
            {
                using var input = file.OpenRead();
                var permission = ReadPermission(input, issuer);
                OfflineLicense.Clear(permission.Videos);
                if (permission.Device == id) return permission;
            }
            catch (Exception error) when (InvalidCopy(error)) { }
        }
        return null;
    }

    private static bool InvalidCopy(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or JsonException or CryptographicException;

    private static OfflinePermission ReadPermission(Stream input, RSA issuer)
    {
        byte[] bytes = OfflineLicense.Read(input);
        try { return OfflineLicense.Verify(bytes, issuer, DateTimeOffset.UtcNow); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public OfflinePermission Import(Stream input)
    {
        byte[] bytes = OfflineLicense.Read(input);
        try
        {
            using var issuer = OpenIssuer();
            var permission = OfflineLicense.Verify(bytes, issuer, DateTimeOffset.UtcNow);
            OfflineLicense.Clear(permission.Videos);
            using var device = openDevice();
            if (permission.Device != Protocol.Device(device.ExportSubjectPublicKeyInfo()))
                throw new InvalidDataException("授权属于其他设备，请使用本机的设备申请文件重新签发。");
            Directory.CreateDirectory(directory);
            WriteFile(Path.Combine(directory, permission.Id.ToString("N") + ".svlicense"), bytes);
            // Older installations and stores without a readable index fall back to file timestamps.
            try { WriteFile(LastImport, permission.Id.ToByteArray()); }
            catch (Exception error) when (InvalidCopy(error)) { }
            return permission;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public (byte[] Key, DateTimeOffset Expires, string Author) Open(Guid video, string? password = null, OfflineMember? member = null) =>
        OpenCore(video, password, member, member?.Name);

    public (byte[] Key, DateTimeOffset Expires, string Author) OpenForLocalMember(Guid video, string name, string? password) =>
        OpenCore(video, password, null, name);

    private (byte[] Key, DateTimeOffset Expires, string Author) OpenCore(Guid video, string? password,
        OfflineMember? member, string? memberName)
    {
        PlaybackPassword.Verify(password);
        member?.CheckDate();
        // A library account can derive a candidate for any ID. Check explicit device grants first.
        if (member != null && (!Directory.Exists(directory) || !Directory.EnumerateFiles(directory, "*.svlicense").Any()))
            return member.Open(video);
        using var issuer = OpenIssuer();
        using var device = openDevice();
        string deviceId = Protocol.Device(device.ExportSubjectPublicKeyInfo());
        byte[]? key = null;
        string author = "";
        DateTimeOffset expiry = DateTimeOffset.MinValue;
        try
        {
            if (Directory.Exists(directory))
                foreach (string path in Directory.EnumerateFiles(directory, "*.svlicense"))
                {
                    try
                    {
                        using var source = File.OpenRead(path);
                        var permission = ReadPermission(source, issuer);
                        try
                        {
                            if (permission.Device != deviceId || permission.Expires <= expiry ||
                                (memberName != null && permission.Member != memberName) ||
                                !permission.Videos.TryGetValue(video, out var candidate)) continue;
                            var unwrapped = device.Decrypt(candidate.Key, RSAEncryptionPadding.OaepSHA256);
                            if (unwrapped.Length != 32)
                            {
                                CryptographicOperations.ZeroMemory(unwrapped);
                                continue;
                            }
                            if (key is not null) CryptographicOperations.ZeroMemory(key);
                            key = unwrapped;
                            author = candidate.Author;
                            expiry = permission.Expires;
                        }
                        finally { OfflineLicense.Clear(permission.Videos); }
                    }
                    catch (Exception error) when (InvalidCopy(error)) { }
                }
            if (member != null && key == null) return member.Open(video);
            if (member != null && member.Expires < expiry) expiry = member.Expires;
            return key is null
                ? throw new InvalidOperationException("此视频缺少有效授权，请登录离线账号或导入授权文件。")
                : (key.ToArray(), expiry, author);
        }
        finally { if (key is not null) CryptographicOperations.ZeroMemory(key); }
    }

    private RSA OpenIssuer()
    {
        if (string.IsNullOrWhiteSpace(issuerPublicKey))
            throw new InvalidOperationException("此播放器尚未配置发行方公钥，请使用管理员提供的播放器安装包。");
        var issuer = RSA.Create();
        try { issuer.ImportFromPem(issuerPublicKey); return issuer; }
        catch { issuer.Dispose(); throw; }
    }

    public static void WriteFile(string path, byte[] contents)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, contents);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
