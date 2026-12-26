using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SecureVideo.Player;

internal static class Program
{
    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
        Console.WriteLine("OK " + description);
    }

    [STAThread]
    static void Main()
    {
        _ = new Application();
        var main = new MainWindow();
        void Call(string method, params object?[] values) =>
            typeof(MainWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, values);
        var tools = (ColumnDefinition)main.FindName("ToolsColumn");
        var splitter = (GridSplitter)main.FindName("PanelSplitter");
        Call("GuestClick", null, null);
        Check(splitter.Visibility == Visibility.Collapsed, "hidden without playlist");
        Call("AddPlaylistEntries", (object)new PlaylistEntry[] { new("test.mp4") });
        Check(splitter.Visibility == Visibility.Visible && tools.Width.Value == 338, "playlist splitter");
        tools.Width = new GridLength(402);
        Call("PanelResized", null, null);
        Call("ToggleFullscreen");
        Check(splitter.Visibility == Visibility.Collapsed && tools.Width.IsAuto, "no fullscreen gutter");
        Call("ToggleFullscreen");
        Check(tools.Width.Value == 402, "restore width");
        var target = new Window { Width = 560, Height = 350, WindowStyle = WindowStyle.None,
            ShowInTaskbar = false, ShowActivated = false, Background = System.Windows.Media.Brushes.SteelBlue };
        var handle = new System.Windows.Interop.WindowInteropHelper(target).EnsureHandle();
        target.Show();
        main.Close();
        var test = Task.Run(() => TestEncoder(handle));
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = test.ContinueWith(_ => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        test.GetAwaiter().GetResult();
        target.Close();
    }

    private static async Task TestEncoder(nint handle)
    {
        var track = new RecordingTrack();
        var input = new short[9600];
        Array.Fill(input, (short)8000);
        track.Add(MemoryMarshal.AsBytes(input.AsSpan()), 14400);
        var mixed = new short[28800];
        track.Mix(mixed, 2);
        Check(mixed.Take(19200).All(v => v == 0) && mixed.Skip(19200).All(v => v == 4000), "loopback silence and mixing");
        var tmp = Directory.CreateTempSubdirectory("recording-test-");
        try
        {
            var date = new DateTime(2026, 12, 26);
            Check(RecordingName.Suggest(tmp.FullName, date) == "20261226_001", "first index");
            File.WriteAllText(Path.Combine(tmp.FullName, "20261226_009.mp4"), "");
            Check(RecordingName.Suggest(tmp.FullName, date) == "20261226_010", "next index");
            Check(RecordingName.Suggest(tmp.FullName, date.AddDays(1)) == "20261227_001", "daily reset");
            Check(RecordingName.Validate(tmp.FullName, "教程.MP4") == "教程.mp4", "single extension");
            foreach (string invalid in new[] { " ", ".mp4", "CON", @"..\test", "abc?", "20261226_009" })
            {
                try { RecordingName.Validate(tmp.FullName, invalid); throw new Exception("accepted " + invalid); }
                catch (ArgumentException) { }
            }
            string exe = Security.VerifyFfmpeg(true);
            foreach (int count in new[] { 0, 1, 2 })
            {
                string path = Path.Combine(tmp.FullName, $"测试 {count}.mp4");
                using var stop = new CancellationTokenSource(2300);
                var tracks = Enumerable.Range(0, count).Select(_ => new RecordingTrack()).ToList();
                foreach (var t in tracks) t.Add(MemoryMarshal.AsBytes(input.AsSpan()), 4800);
                string[] source = count == 0
                    ? ["-f", "gdigrab", "-framerate", "30", "-draw_mouse", "0", "-video_size", "480x270",
                        "-offset_x", "12", "-offset_y", "18", "-i", $"hwnd={handle}"]
                    : ["-re", "-readrate_initial_burst", "0", "-f", "lavfi", "-i", "testsrc2=size=480x270:rate=30"];
                await ScreenRecorder.EncodeAsync(exe, source,
                    new Int32Rect(0, 0, 480, 270), path, tracks, new Stopwatch(), stop.Token).ConfigureAwait(false);
                var info = new ProcessStartInfo(Path.GetFullPath("artifacts/ffmpeg-tools/ffprobe.exe"))
                    { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true };
                foreach (var arg in new[] { "-v", "error", "-show_streams", "-of", "json", path }) info.ArgumentList.Add(arg);
                using var probe = Process.Start(info)!;
                using var report = JsonDocument.Parse(probe.StandardOutput.ReadToEnd());
                var streams = report.RootElement.GetProperty("streams");
                Check(streams.GetArrayLength() == (count == 0 ? 1 : 2), $"stream count for {count} audio sources");
                Check(streams[0].GetProperty("codec_name").GetString() == "h264" && streams[0].GetProperty("height").GetInt32() == 270, "H264 region size");
                foreach (var stream in streams.EnumerateArray())
                {
                    var duration = double.Parse(stream.GetProperty("duration").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                    Check(duration is > 1.6 and < 3.2, $"{stream.GetProperty("codec_name")} duration {duration}");
                }
            }
        }
        finally { tmp.Delete(true); }
    }
}
