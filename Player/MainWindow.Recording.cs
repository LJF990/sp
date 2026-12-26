using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace SecureVideo.Player;

public partial class MainWindow
{
    private CancellationTokenSource? recordingStop;
    private bool recordingActive => recordingStop is not null;
    private bool closeAfterRecording;
    private string? recordingFolder;
    private bool recordSound = true, recordMic;

    private async void RecordClick(object sender, RoutedEventArgs e)
    {
        if (recordingStop is { } current) { current.Cancel(); return; }
        if (session is null) return;
        if (offlinePlayback || (playbackCancellation is not null && playback is null))
        {
            Status.Text = "请先停止加密视频或等待视频加载完成，再录制屏幕。";
            return;
        }
        var menu = new RecordingMenu(this, recordingFolder ?? DefaultOutputFolder());
        menu.SystemSound.IsChecked = recordSound;
        menu.Microphone.IsChecked = recordMic;
        if (menu.ShowDialog() != true || offlinePlayback || session is null) return;
        recordingFolder = menu.Folder;
        recordSound = menu.SystemSound.IsChecked == true;
        recordMic = menu.Microphone.IsChecked == true;
        using var stop = new CancellationTokenSource();
        recordingStop = stop;
        RecordButton.Content = "■  停止录制";
        var previous = WindowState;
        RecordingBar? bar = null;
        try
        {
            VerifyPlaybackProtection();
            var monitor = MonitorWorkArea.GetBounds(window) ?? throw new IOException("无法获取显示器尺寸。");
            var dpi = VisualTreeHelper.GetDpi(this);
            var area = new Int32Rect(monitor.X, monitor.Y, monitor.Width & ~1, monitor.Height & ~1);
            WindowState = WindowState.Minimized;
            if (menu.SelectRegion)
            {
                var picker = new RegionPicker(monitor, dpi);
                if (picker.ShowDialog() != true) { Status.Text = "已取消录屏。"; return; }
                area = picker.Area;
            }
            await Task.Delay(250, stop.Token);
            string name = menu.FileName;
            bar = new RecordingBar(monitor, dpi, stop);
            bar.Show();
            Status.Text = $"正在录屏 · {area.Width} × {area.Height} · {name}";
            await Task.Run(() => ScreenRecorder.RecordAsync(menu.Folder, name, area, recordSound, recordMic, stop.Token));
            Status.Text = File.Exists(Path.Combine(menu.Folder, name))
                ? $"录屏已保存到 {Path.Combine(menu.Folder, name)}" : "已取消录屏。";
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { Status.Text = "已取消录屏。"; }
        catch (Exception ex) { Status.Text = $"录屏未完成。{ex.Message}"; }
        finally
        {
            bar?.Close();
            recordingStop = null;
            RecordButton.Content = "●  录制屏幕";
            if (closeAfterRecording) Close();
            else if (WindowState == WindowState.Minimized) { WindowState = previous; Activate(); }
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (recordingStop is not { } active) return;
        e.Cancel = true;
        closeAfterRecording = true;
        active.Cancel();
    }
}
