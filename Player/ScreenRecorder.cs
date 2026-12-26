using System.Diagnostics;
using System.IO;
using System.Windows;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SecureVideo.Player;

// WASAPI loopback stops sending packets during silence. Place incoming packets
// on a bounded timeline so silent intervals and late starts don't shift the mix.
internal sealed class RecordingTrack
{
    internal const int Rate = 48000;
    internal const int FrameBytes = 4;
    private readonly byte[] ring = new byte[Rate * FrameBytes];
    private long written, consumed;

    public void Add(ReadOnlySpan<byte> packet, long endFrame)
    {
        lock (ring)
        {
            long start = endFrame - packet.Length / FrameBytes;
            if (Math.Abs(start - written) < Rate / 25) start = written;
            start = Math.Max(start, Math.Max(written, consumed));
            int size = (int)Math.Min(packet.Length, Math.Max(0, consumed + Rate - start) * FrameBytes);
            int offset = (int)(start % Rate) * FrameBytes;
            int first = Math.Min(size, ring.Length - offset);
            packet[..first].CopyTo(ring.AsSpan(offset));
            packet[first..size].CopyTo(ring);
            written = start + size / FrameBytes;
        }
    }

    public void Mix(Span<short> output, int sources)
    {
        lock (ring)
        {
            var samples = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(ring);
            int offset = (int)(consumed % Rate) * 2;
            for (int i = 0; i < output.Length; i++)
            {
                output[i] += (short)(samples[offset] / sources);
                samples[offset] = 0;
                if (++offset == samples.Length) offset = 0;
            }
            consumed += output.Length / 2;
        }
    }
}

internal static class ScreenRecorder
{
    public static async Task RecordAsync(string directory, string name, Int32Rect area, bool desktopAudio,
        bool microphone, CancellationToken stop)
    {
        Directory.CreateDirectory(directory);
        string executable = Security.VerifyFfmpeg(true);
        var clock = new Stopwatch();
        var devices = new List<WasapiCapture>();
        var tracks = new List<RecordingTrack>();
        using var audioFailure = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stop, audioFailure.Token);
        string? failure = null;
        void OpenDevice(bool loopback)
        {
            string label = loopback ? "系统声音" : "麦克风";
            try
            {
                WasapiCapture device = loopback ? new WasapiLoopbackCapture() : new WasapiCapture();
                devices.Add(device);
                var track = new RecordingTrack();
                tracks.Add(track);
                device.WaveFormat = new WaveFormat(RecordingTrack.Rate, 16, 2);
                device.DataAvailable += (_, e) =>
                {
                    if (clock.IsRunning)
                        track.Add(e.Buffer.AsSpan(0, e.BytesRecorded), (long)(clock.Elapsed.TotalSeconds * RecordingTrack.Rate));
                };
                device.RecordingStopped += (_, e) =>
                {
                    if (e.Exception is null || stop.IsCancellationRequested || !clock.IsRunning) return;
                    failure = $"{label}采集已中断，录制已停止。{e.Exception.Message}";
                    audioFailure.Cancel();
                };
                device.StartRecording();
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"无法录制{label}，请检查默认设备和权限，或取消勾选该项。{ex.Message}", ex);
            }
        }

        try
        {
            if (desktopAudio) OpenDevice(true);
            if (microphone) OpenDevice(false);
            if (stop.IsCancellationRequested) return;
            string[] input = ["-f", "gdigrab", "-framerate", "30", "-draw_mouse", "1",
                "-offset_x", area.X.ToString(), "-offset_y", area.Y.ToString(),
                "-video_size", $"{area.Width}x{area.Height}", "-i", "desktop"];
            await EncodeAsync(executable, input, area, Path.Combine(directory, name), tracks, clock, linked.Token);
            if (failure != null) throw new IOException(failure);
        }
        finally
        {
            clock.Stop();
            foreach (var device in devices) device.Dispose();
        }
    }

    internal static async Task EncodeAsync(string executable, string[] input, Int32Rect area, string path,
        List<RecordingTrack> tracks, Stopwatch clock, CancellationToken stop)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        void Args(params string[] args) { foreach (var arg in args) info.ArgumentList.Add(arg); }
        Args("-hide_banner", "-loglevel", "error", "-n", "-probesize", "32", "-analyzeduration", "0");
        Args(input);
        if (tracks.Count > 0)
        {
            Args("-probesize", "32", "-analyzeduration", "0", "-f", "s16le", "-ar", "48000",
                "-ac", "2", "-i", "pipe:0", "-c:a", "aac", "-b:a", "160k", "-shortest");
        }
        else Args("-an");
        int bitrate = Math.Clamp((int)(area.Width * (long)area.Height / 300), 1000, 32000);
        Args("-c:v", "libopenh264", "-b:v", $"{bitrate}k", "-g", "60", "-pix_fmt", "yuv420p",
            "-fps_mode", "vfr", "-movflags", "+frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", path);
        using var process = new Process { StartInfo = info };
        process.Start();
        clock.Start();
        var errors = process.StandardError.ReadToEndAsync();
        var exited = process.WaitForExitAsync();
        using var done = CancellationTokenSource.CreateLinkedTokenSource(stop);
        try
        {
            var pump = tracks.Count == 0 ? Task.Delay(Timeout.Infinite, done.Token)
                : PumpAsync(process.StandardInput.BaseStream, tracks, clock, done.Token);
            await Task.WhenAny(exited, pump);
            done.Cancel();
            try
            {
                if (tracks.Count > 0) await pump;
                else if (!process.HasExited) await process.StandardInput.BaseStream.WriteAsync(new byte[] { (byte)'q' });
            }
            catch (OperationCanceledException) when (done.IsCancellationRequested) { }
            catch (IOException) { /* A closed pipe is diagnosed from the encoder exit code below. */ }
            try { process.StandardInput.Close(); } catch (IOException) { }
            await exited.WaitAsync(TimeSpan.FromSeconds(15));
            string error = (await errors).Trim();
            if (process.ExitCode != 0 || !stop.IsCancellationRequested || new FileInfo(path).Length < 1024)
                throw new IOException($"录屏失败，请检查保存空间和显示器设置。{error[..Math.Min(error.Length, 320)]}");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private static async Task PumpAsync(Stream pipe, List<RecordingTrack> tracks, Stopwatch clock, CancellationToken stop)
    {
        const int frames = RecordingTrack.Rate / 50;
        var block = new byte[frames * RecordingTrack.FrameBytes];
        long sent = 0;
        long end = long.MaxValue;
        while (true)
        {
            if (stop.IsCancellationRequested && end == long.MaxValue)
                end = (long)(clock.Elapsed.TotalSeconds * RecordingTrack.Rate);
            if (sent >= end) return;
            // Allow time for the endpoint's audio packet to arrive before emitting silence.
            double delay = 160 + sent * 1000.0 / RecordingTrack.Rate - clock.Elapsed.TotalMilliseconds;
            if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay));
            Array.Clear(block);
            foreach (var track in tracks)
                track.Mix(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(block), tracks.Count);
            await pipe.WriteAsync(block.AsMemory()).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            sent += frames;
        }
    }
}
