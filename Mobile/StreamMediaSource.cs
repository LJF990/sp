using Android.Media;
using Stream = System.IO.Stream;
using Android.OS;
using Microsoft.Win32.SafeHandles;

namespace SecureVideo.Mobile;

internal sealed class DocumentFile : IDisposable
{
    private readonly ParcelFileDescriptor descriptor;
    public FileStream Stream { get; }

    public DocumentFile(Android.Content.ContentResolver resolver, Android.Net.Uri uri)
    {
        descriptor = resolver.OpenFileDescriptor(uri, "r") ?? throw new IOException("无法打开文件。");
        try
        {
            Stream = new FileStream(new SafeFileHandle((nint)descriptor.Fd, ownsHandle: false), FileAccess.Read);
            if (!Stream.CanSeek)
            {
                Stream.Dispose();
                throw new IOException("此文件来源不支持定位，请从手机本地存储选择文件。");
            }
        }
        catch { descriptor.Dispose(); throw; }
    }

    public void Dispose()
    {
        try { Stream.Dispose(); }
        finally { descriptor.Dispose(); }
    }
}

internal sealed class StreamMediaSource(Stream input, DocumentFile file, CancellationToken token) : MediaDataSource
{
    private readonly object gate = new();
    private readonly long length = input.Length;
    private bool closed;
    private string? failure;

    public string? Failure => Volatile.Read(ref failure);
    public override long Size => length;

    public override int ReadAt(long position, byte[]? buffer, int offset, int size)
    {
        lock (gate)
        {
            if (closed || token.IsCancellationRequested) return -1;
            if (size == 0) return 0;
            if (buffer is null || position < 0 || offset < 0 || size < 0 || offset > buffer.Length - size ||
                position >= length) return -1;
            try
            {
                input.Position = position;
                int read = input.Read(buffer, offset, size);
                return read == 0 ? -1 : read;
            }
            catch (Exception error)
            {
                // A managed exception must never escape Android's native decoder callback.
                if (!token.IsCancellationRequested) Volatile.Write(ref failure, error.Message);
                return -1;
            }
        }
    }

    public override void Close()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            try { if (!ReferenceEquals(input, file.Stream)) input.Dispose(); }
            catch (Exception error) { Android.Util.Log.Warn("SecureVideo", error.Message); }
            finally
            {
                try { file.Dispose(); }
                catch (Exception error) { Android.Util.Log.Warn("SecureVideo", error.Message); }
            }
        }
    }
}
