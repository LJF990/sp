using System.Security.Cryptography;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;

namespace SecureVideo.Mobile;

internal sealed class AndroidVideoDecryptor : IVideoBlockDecryptor
{
    private readonly Cipher cipher;
    private readonly SecretKeySpec key;
    private readonly byte[] combined = new byte[VideoHeader.DefaultBlockSize + VideoHeader.TagSize];

    public AndroidVideoDecryptor(byte[] keyBytes)
    {
        cipher = Cipher.GetInstance("AES/GCM/NoPadding")!;
        try { key = new SecretKeySpec(keyBytes, "AES"); }
        catch { cipher.Dispose(); throw; }
    }

    public void Decrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag,
        Span<byte> plaintext, byte[] associatedData)
    {
        ciphertext.CopyTo(combined);
        tag.CopyTo(combined.AsSpan(ciphertext.Length));
        byte[]? result = null;
        try
        {
            using var parameters = new GCMParameterSpec(VideoHeader.TagSize * 8, nonce.ToArray());
            cipher.Init(Javax.Crypto.CipherMode.DecryptMode, key, parameters);
            cipher.UpdateAAD(associatedData);
            // DoFinal verifies the tag before returning any decrypted bytes, including for the empty header payload.
            result = cipher.DoFinal(combined, 0, ciphertext.Length + tag.Length) ??
                throw new CryptographicException("无法解密视频数据。");
            if (result.Length != plaintext.Length) throw new CryptographicException("视频解密长度无效。");
            result.AsSpan().CopyTo(plaintext);
        }
        catch (GeneralSecurityException error)
        {
            throw new CryptographicException("加密视频校验失败。请检查文件是否完整。", error);
        }
        finally
        {
            if (result is not null) CryptographicOperations.ZeroMemory(result);
        }
    }

    public void Dispose()
    {
        try { cipher.Dispose(); }
        finally { key.Dispose(); }
    }
}
