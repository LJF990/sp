using System.Security.Cryptography;

namespace SecureVideo;

public sealed class PlaybackPasswordRequiredException()
    : UnauthorizedAccessException("请输入本机播放密码。");

public sealed class OfflinePlaybackPassword(string path)
{
    private const int SaltLength = 16;
    private const int HashLength = 32;

    public bool IsConfigured => File.Exists(path);

    public void Verify(string? password)
    {
        byte[] saved = new byte[SaltLength + HashLength];
        try
        {
            try
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                input.ReadExactly(saved);
                if (input.ReadByte() != -1) throw new InvalidDataException("本机密码记录无效。");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            catch (EndOfStreamException) { throw new InvalidDataException("本机密码记录无效。"); }

            if (password is null) throw new PlaybackPasswordRequiredException();
            if (password.Length is < Protocol.MinimumPasswordLength or > Protocol.MaximumPasswordLength ||
                !Protocol.CheckPassword(password, saved.AsSpan(0, SaltLength), saved.AsSpan(SaltLength)))
                throw new UnauthorizedAccessException("本机播放密码不正确。");
        }
        finally { CryptographicOperations.ZeroMemory(saved); }
    }

    public void Change(string? current, string next, string confirmation)
    {
        if (next.Length is < Protocol.MinimumPasswordLength or > Protocol.MaximumPasswordLength)
            throw new ArgumentException($"密码长度须为 {Protocol.MinimumPasswordLength}–{Protocol.MaximumPasswordLength} 个字符。");
        if (!string.Equals(next, confirmation, StringComparison.Ordinal))
            throw new ArgumentException("两次输入的新密码不一致。");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var gate = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Verify(current);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltLength);
        byte[] hash = Protocol.Password(next, salt);
        byte[] record = [.. salt, .. hash];
        try { OfflineLicenseStore.WriteFile(path, record); }
        finally
        {
            CryptographicOperations.ZeroMemory(hash);
            CryptographicOperations.ZeroMemory(record);
        }
    }
}
