using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SecureVideo.Player;

public partial class MainWindow
{
    private CancellationTokenSource? recordingStop;
    private bool recordingActive => recordingStop is not null;
    private bool closeAfterRecording;
    private string? recordingFolder;
    private bool recordSound = true, recordMic;

    private void RecordClick(object sender, RoutedEventArgs e)
    {
        if (recordingStop is { } current) { current.Cancel(); return; }
        if (session is null) return;
        if (offlinePlayback || (playbackCancellation is not null && playback is null))
        {
            Status.Text = "请先停止加密视频或等待视频加载完成，再录制屏幕。";
            return;
        }
        try
        {
            VerifyPlaybackProtection();
            var monitor = MonitorWorkArea.GetBounds(window) ?? throw new IOException("无法获取显示器尺寸。");
            var dpi = VisualTreeHelper.GetDpi(this);
            async Task Pick(string label, int minimum, Func<Int32Rect, Task> selected)
            {
                var previous = WindowState;
                try
                {
                    WindowState = WindowState.Minimized;
                    var picker = new RegionPicker(monitor, dpi, label, minimum);
                    if (picker.ShowDialog() != true) return;
                    await Task.Delay(160);
                    await selected(picker.Area);
                }
                finally
                {
                    WindowState = previous;
                    Activate();
                }
            }

            var menu = new RecordingMenu(this, recordingFolder ?? DefaultOutputFolder(), RecordingAreas.Load(monitor),
                Pick, areas => areas.Save());
            menu.SystemSound.IsChecked = recordSound;
            menu.Microphone.IsChecked = recordMic;
            menu.StartRequested += region => StartRecording(menu, region, monitor, dpi);
            RecordingSettings.Content = menu;
            LayoutRoot.IsEnabled = false;
            RecordingOverlay.Visibility = Visibility.Visible;
            SlideDrawer(RecordingDrawerOffset);
            CloseRecordingDrawerButton.Focus();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private static void SlideDrawer(TranslateTransform offset) =>
        offset.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(470, 0, TimeSpan.FromMilliseconds(210))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

    private void CloseRecordingDrawerClick(object sender, RoutedEventArgs e) => CloseRecordingDrawer();

    private void CloseRecordingDrawer()
    {
        RecordingOverlay.Visibility = Visibility.Collapsed;
        RecordingSettings.Content = null;
        LayoutRoot.IsEnabled = true;
        RecordButton.Focus();
    }

    private async void StartRecording(RecordingMenu menu, bool region, Int32Rect monitor, DpiScale dpi)
    {
        CloseRecordingDrawer();
        if (offlinePlayback || session == null) return;
        recordingFolder = menu.Folder;
        recordSound = menu.SystemSound.IsChecked == true;
        recordMic = menu.Microphone.IsChecked == true;
        using var stop = new CancellationTokenSource();
        recordingStop = stop;
        ShowLoginButton.IsEnabled = false;
        RecordButton.Content = "■  停止录制";
        var previous = WindowState;
        RecordingBar? bar = null;
        int saved = 0;
        try
        {
            VerifyPlaybackProtection();
            var area = new Int32Rect(monitor.X, monitor.Y, monitor.Width & ~1, monitor.Height & ~1);
            WindowState = WindowState.Minimized;
            await Task.Delay(250, stop.Token);
            var areas = menu.Areas;
            if (region) area = areas.Video;
            bool readFirstTitle = menu.AutoName && (menu.Continuous || menu.FileName.Length == 0);
            var ocr = readFirstTitle || menu.UseTiming ? new RecordingOcr() : null;
            var seen = new HashSet<string>();
            string result = "已取消录屏。";
            while (!stop.IsCancellationRequested)
            {
                RecordingPlan plan;
                try
                {
                    if (MonitorWorkArea.GetBounds(window) != monitor)
                        throw new InvalidOperationException("显示器发生变化，请重新框选。");
                    if (saved == 0)
                    {
                        plan = ocr == null ? new(menu.FileName, null) :
                            await ocr.Scan(areas, readFirstTitle, menu.UseTiming, menu.FileName,
                                menu.ManualProgress, menu.ManualSpeed);
                    }
                    else
                    {
                        var next = await RecordingPlan.NextAsync(() =>
                        {
                            if (MonitorWorkArea.GetBounds(window) != monitor)
                                throw new InvalidDataException("显示器发生变化，请重新框选。");
                            return ocr!.Scan(areas, true, true, "");
                        }, seen, stop.Token);
                        if (next == null) { result += " 未检测到新的标题，连续录制已结束。"; break; }
                        plan = next;
                    }
                }
                catch (InvalidDataException error) when (saved > 0) { result += " 已停止续录。" + error.Message; break; }
                if (stop.IsCancellationRequested) break;
                seen.Add(plan.Identity);
                string name = saved == 0 && menu.FileName.Length > 0 ? menu.FileName : plan.FileName(menu.Folder);
                bar ??= new RecordingBar(monitor, dpi, stop);
                if (!bar.IsVisible) bar.Show();
                string label = plan.Duration == null ? name : $"{plan.Speed:0.##}× · {name}";
                bar.Begin(label, plan.Duration);
                Status.Text = $"正在录屏 · {area.Width} × {area.Height} · {label}";
                using var episode = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                if (plan.Duration is { } duration) episode.CancelAfter(duration);
                await Task.Run(() => ScreenRecorder.RecordAsync(menu.Folder, name, area, recordSound, recordMic, episode.Token));
                if (!File.Exists(Path.Combine(menu.Folder, name))) break;
                saved++;
                result = $"已保存 {saved} 段录屏 · {Path.Combine(menu.Folder, name)}";
                Status.Text = result;
                if (!menu.Continuous || stop.IsCancellationRequested) break;
                bar.Begin("等待下一集", RecordingPlan.NextEpisodeDelay);
            }
            Status.Text = result;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { if (saved == 0) Status.Text = "已取消录屏。"; }
        catch (Exception ex) { Status.Text = $"录屏未完成。{ex.Message}"; }
        finally
        {
            bar?.Close();
            recordingStop = null;
            ShowLoginButton.IsEnabled = true;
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
