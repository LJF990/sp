using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SecureVideo.Player;

internal static class Program
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    static void Check(bool ok, string description)
    {
        if (!ok) throw new Exception(description);
        Console.WriteLine("OK " + description);
    }

    [STAThread]
    static void Main(string[] args)
    {
        _ = new Application();
        var main = new MainWindow();
        if (args is ["--gpu"])
        {
            TestGpu(main);
            return;
        }
        void Call(string method, params object?[] values) =>
            typeof(MainWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(main, values);
        var emptyAreas = new RecordingAreas(new(0, 0, 1600, 900), default, default, default, default);
        RecordingAreas? persisted = null;
        var menu = new RecordingMenu(main, Path.GetTempPath(), emptyAreas,
            (_, _, selected) => selected(new(10, 10, 100, 40)), areas => persisted = areas);
        var scroll = (ScrollViewer)menu.Content;
        var panel = (StackPanel)scroll.Content;
        static Grid[] RegionRows(StackPanel panel) => panel.Children.OfType<StackPanel>()
            .Select(stack => stack.Children.OfType<Grid>().ToArray()).Single(rows => rows.Length == 4);
        static Button[] RegionButtons(Grid row) => row.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
        var rows = RegionRows(panel);
        var regions = (StackPanel)rows[0].Parent;
        Check(rows.Select(row => RegionButtons(row)[0])
            .Select(System.Windows.Automation.AutomationProperties.GetName)
            .SequenceEqual(["框选录制画面", "框选视频标题", "框选进度／总时长", "框选播放倍速"]), "four ROI controls");
        Check(regions.Children.OfType<TextBox>().Count(box => !box.IsReadOnly && box.Visibility == Visibility.Collapsed) == 2,
            "progress and speed previews are separate and hidden until selected");
        var starts = 0;
        menu.StartRequested += _ => starts++;
        var startButtons = panel.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single();
        ((Button)startButtons.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(starts == 0 && panel.Children.OfType<TextBlock>().Any(label => label.Text == "请先框选录制画面。"),
            "missing ROI keeps recording settings open");
        var videoActions = RegionButtons(rows[0]);
        videoActions[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(persisted?.Video == new Int32Rect(10, 10, 100, 40) &&
            Equals(videoActions[0].Content, "重新框选") && videoActions[1].Visibility == Visibility.Visible,
            "selecting ROI enables reselect and clear");
        videoActions[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(persisted?.Video == default(Int32Rect) && Equals(videoActions[0].Content, "框选") &&
            videoActions[1].Visibility == Visibility.Collapsed, "cancel ROI clears saved rectangle");

        var title = "测试录制标题：怎么学？（上）";
        var savedAreas = emptyAreas with { Title = new(0, 0, 160, 30), TitlePreview = title,
            Progress = new(0, 40, 100, 30), ProgressPreview = "30:00" };
        var savedMenu = new RecordingMenu(main, Path.GetTempPath(), savedAreas,
            (_, _, _) => Task.CompletedTask, areas => persisted = areas);
        var savedPanel = (StackPanel)((ScrollViewer)savedMenu.Content).Content;
        var savedRows = RegionRows(savedPanel);
        var nameBox = (TextBox)savedPanel.Children.OfType<Label>().Single().Target;
        Check(nameBox.Text == title, "saved title fills video name");
        RegionButtons(savedRows[1])[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(nameBox.Text != title && persisted?.TitlePreview == null, "cancel title drops generated name");
        var timingBoxes = ((StackPanel)savedRows[0].Parent).Children.OfType<TextBox>().ToArray();
        void ClickLabel(int index, bool twice = false)
        {
            var label = savedRows[index + 2].Children.OfType<Label>().Single();
            label.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseLeftButtonDownEvent });
            if (twice) label.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = Control.MouseDoubleClickEvent });
        }
        timingBoxes[0].Text = "35:00";
        ClickLabel(0);
        Check(timingBoxes[0].Visibility == Visibility.Collapsed && !savedMenu.UseTiming &&
            savedMenu.Areas.Progress == savedAreas.Progress, "close editor without clearing saved ROI or using hidden override");
        ClickLabel(0, true);
        Check(timingBoxes[0].Visibility == Visibility.Visible && timingBoxes[0].Text == "30:00" &&
            savedMenu.ManualProgress == null, "reopen restores saved recognition");
        RegionButtons(savedRows[2])[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(timingBoxes[0].Visibility == Visibility.Collapsed && persisted?.ProgressPreview == null,
            "cancel progress drops saved result and editor");
        for (int i = 0; i < timingBoxes.Length; i++)
        {
            ClickLabel(i, true);
            var collapse = RegionButtons(savedRows[i + 2])[1];
            Check(timingBoxes[i].Visibility == Visibility.Visible && collapse.Visibility == Visibility.Visible &&
                Equals(collapse.Content, "收起"), "manual editor offers collapse");
            timingBoxes[i].Text = "123";
            ClickLabel(i, i == 1);
            Check(timingBoxes[i].Visibility == Visibility.Collapsed && !savedMenu.UseTiming,
                "repeated label click closes editor and drops manual timing");
            ClickLabel(i, true);
            timingBoxes[i].Text = "123";
            collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(timingBoxes[i].Visibility == Visibility.Collapsed && collapse.Visibility == Visibility.Collapsed &&
                !savedMenu.UseTiming, "collapse button clears only manual input");
            ClickLabel(i, true);
            Check(timingBoxes[i].Visibility == Visibility.Visible, "double click shows editable field");
        }
        timingBoxes[0].Text = "10:00 / 40:00";
        timingBoxes[1].Text = "1.5×";
        var manualStarts = 0;
        savedMenu.StartRequested += _ => manualStarts++;
        var savedStartButtons = savedPanel.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().Single();
        ((Button)savedStartButtons.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(manualStarts == 1 && savedMenu.UseTiming && savedMenu.ManualProgress == "10:00 / 40:00" &&
            savedMenu.ManualSpeed == "1.5×", "manual timing works without ROIs");
        var tools = (ColumnDefinition)main.FindName("ToolsColumn");
        var splitter = (GridSplitter)main.FindName("PanelSplitter");
        main.Show();
        main.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        var mainHandle = new System.Windows.Interop.WindowInteropHelper(main).Handle;
        var workArea = MonitorWorkArea.GetBounds(mainHandle, workArea: true);
        Check(GetWindowRect(mainHandle, out var bounds) && workArea is { } area &&
              Math.Abs(bounds.Left + bounds.Right - 2 * area.X - area.Width) <= 2 &&
              Math.Abs(bounds.Top + bounds.Bottom - 2 * area.Y - area.Height) <= 2,
            $"startup window centered on the monitor work area (window {bounds.Left},{bounds.Top},{bounds.Right},{bounds.Bottom}, work area {workArea})");
        var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(main);
        Check(chrome.CornerRadius == new CornerRadius(12) && !main.AllowsTransparency &&
            Security.IsWindowProtected(new System.Windows.Interop.WindowInteropHelper(main).Handle),
            "rounded main window keeps native display protection");
        Call("ShowLoginClick", null, null);
        var savedAccounts = (ComboBox)main.FindName("SavedAccounts");
        savedAccounts.ItemsSource = new[] { new SecureVideo.RememberedAccount("管理员", "sample-admin", true),
            new SecureVideo.RememberedAccount("使用其他账号", "") };
        savedAccounts.SelectedIndex = 0;
        ((DockPanel)main.FindName("SavedAccountRow")).Visibility = Visibility.Visible;
        main.UpdateLayout();
        var selectedAccount = (ContentPresenter)savedAccounts.Template.FindName("SelectedItemPresenter", savedAccounts);
        Check(System.Windows.Media.VisualTreeHelper.GetChild(selectedAccount, 0) is TextBlock { Text: "管理员" },
            "selected account shows label");
        var loginOverlay = (Grid)main.FindName("LoginOverlay");
        Check(loginOverlay.Children[1] is Border { HorizontalAlignment: HorizontalAlignment.Center,
            VerticalAlignment: VerticalAlignment.Center }, "centered login dialog");
        Check(main.FindName("ImportAccountTextButton") is Button { IsVisible: true },
            "TXT import is available with a saved account selected");
        var importedAccount = (TextBox)main.FindName("Account");
        string accountText = "SV2-" + new string('A', 936);
        using (var input = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("\uFEFF" + accountText.Insert(84, "\r\n"))))
            Call("FillLoginFromText", input);
        Check(savedAccounts.SelectedIndex == 1 && importedAccount.IsVisible && importedAccount.Text == accountText &&
            main.FindName("Password") is PasswordBox { Password.Length: 0 },
            "TXT import switches to manual entry and fills only the account");
        using (var input = new MemoryStream("not an account"u8.ToArray()))
        {
            try { Call("FillLoginFromText", input); throw new InvalidOperationException("Invalid TXT was accepted"); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { }
        }
        Check(importedAccount.Text == accountText, "invalid TXT leaves the existing input intact");
        Call("CloseLoginClick", null, null);
        var grantOverlay = (Grid)main.FindName("GrantOverlay");
        var generatedAccount = (TextBox)main.FindName("GeneratedAccount");
        grantOverlay.Visibility = Visibility.Visible;
        const string sampleAccount = "SV1-clipboard-test";
        Call("ShowGeneratedAccount", sampleAccount);
        main.UpdateLayout();
        Check(generatedAccount.IsReadOnly && generatedAccount.IsVisible &&
            main.FindName("GrantConfirm") is Button { IsVisible: false } &&
            main.FindName("CopyGeneratedAccount") is Button { IsVisible: true }, "generated account can be copied again");
        const int clipboardBusy = unchecked((int)0x800401D0);
        var retryAttempts = 0;
        var copy = main.CopyGeneratedAccountAsync(text =>
        {
            Check(text == sampleAccount, "retry uses the same account");
            if (++retryAttempts < 2) throw new ExternalException("clipboard busy", clipboardBusy);
        }, CancellationToken.None);
        var clipboardFrame = new DispatcherFrame();
        copy.GetAwaiter().OnCompleted(() => clipboardFrame.Continue = false);
        Dispatcher.PushFrame(clipboardFrame);
        Check(retryAttempts == 2 && copy.GetAwaiter().GetResult().StartsWith("已复制"), "temporary clipboard contention is retried");
        var blocked = main.CopyGeneratedAccountAsync(_ => throw new ExternalException("clipboard busy", clipboardBusy),
            CancellationToken.None);
        clipboardFrame = new DispatcherFrame();
        blocked.GetAwaiter().OnCompleted(() => clipboardFrame.Continue = false);
        Dispatcher.PushFrame(clipboardFrame);
        Check(blocked.GetAwaiter().GetResult().Contains("导出 TXT") &&
            generatedAccount.Text == sampleAccount, "clipboard failure preserves the generated account");
        Call("CloseGrant");
        Check(generatedAccount.Text.Length == 0, "closing the drawer clears the generated account");
        Call("GuestClick", null, null);
        main.UpdateLayout();
        Check(main.FindName("LogoutButton") is Button { IsVisible: true, Content: "返回首页" } &&
            main.FindName("ShowLoginButton") is Button { IsVisible: true }, "guest can log in or return to device request");
        var openVideo = (Button)main.FindName("PromptOpen");
        var buttonChrome = (Border)openVideo.Template.FindName("Chrome", openVideo);
        var chromeBounds = buttonChrome.TransformToAncestor(openVideo)
            .TransformBounds(new Rect(buttonChrome.RenderSize));
        Check(openVideo.ActualWidth - chromeBounds.Width >= 23 &&
              openVideo.ActualHeight - chromeBounds.Height >= 13, "open video hit area extends beyond button");
        double centerX = chromeBounds.Left + chromeBounds.Width / 2;
        double centerY = chromeBounds.Top + chromeBounds.Height / 2;
        Check(new Point[] { new(4, centerY), new(openVideo.ActualWidth - 4, centerY),
                new(centerX, 2), new(centerX, openVideo.ActualHeight - 2) }
            .All(point => openVideo.InputHitTest(point) != null), "open video transparent edges accept input");
        main.Hide();
        Check(splitter.Visibility == Visibility.Collapsed, "hidden without playlist");
        Call("AddPlaylistEntries", (object)new PlaylistEntry[] { new("test.mp4") });
        Check(splitter.Visibility == Visibility.Visible && tools.Width.Value == 338, "playlist splitter");
        tools.Width = new GridLength(402);
        Call("PanelResized", null, null);
        Call("ToggleFullscreen");
        Check(splitter.Visibility == Visibility.Collapsed && tools.Width.IsAuto, "no fullscreen gutter");
        Check(System.Windows.Shell.WindowChrome.GetWindowChrome(main) is null, "fullscreen removes the window frame");
        Call("ToggleFullscreen");
        Check(tools.Width.Value == 402, "restore width");
        Check(System.Windows.Shell.WindowChrome.GetWindowChrome(main)?.CornerRadius == new CornerRadius(12), "restore rounded window frame");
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

    private static unsafe void TestGpu(MainWindow main)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        string file = Path.Combine(Path.GetTempPath(), $"gpu-test-{Guid.NewGuid():N}.mp4");
        try
        {
            Security.LoadFfmpeg();
            var start = new ProcessStartInfo(Security.VerifyFfmpeg(true)) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[] { "-v", "error", "-f", "lavfi", "-i", "color=red:size=1920x1080:rate=24",
                "-t", "2", "-c:v", "libopenh264", "-g", "12", file }) start.ArgumentList.Add(arg);
            using var generator = Process.Start(start)!;
            generator.WaitForExit();
            Check(generator.ExitCode == 0, "generate H264");
            main.Show();
            typeof(MainWindow).GetMethod("GuestClick", flags)!.Invoke(main, [null, null]);
            var task = main.Dispatcher.InvokeAsync(() =>
                (Task)typeof(MainWindow).GetMethod("OpenVideoAsync", flags)!.Invoke(main, [file])!).Task.Unwrap();
            var loop = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            bool checkedColor = false;
            int red = 0, green = 0, blue = 0;
            var label = (TextBlock)main.FindName("ResolutionLabel");
            timer.Tick += (_, _) =>
            {
                if (checkedColor || typeof(MainWindow).GetField("gpuSurface", flags)!.GetValue(main) is not GpuVideoSurface gpu) return;
                var display = (Vortice.Direct3D9.IDirect3DDevice9Ex)typeof(GpuVideoSurface).GetField("display", flags)!.GetValue(gpu)!;
                var output = (Vortice.Direct3D9.IDirect3DSurface9)typeof(GpuVideoSurface).GetField("backBuffer", flags)!.GetValue(gpu)!;
                using var read = display.CreateOffscreenPlainSurface(1920, 1080, Vortice.Direct3D9.Format.X8R8G8B8,
                    Vortice.Direct3D9.Pool.SystemMemory);
                display.GetRenderTargetData(output, read);
                var map = read.LockRect(Vortice.Direct3D9.LockFlags.ReadOnly);
                try
                {
                    var pixel = (byte*)map.DataPointer + 540 * map.Pitch + 960 * 4;
                    (red, green, blue) = (pixel[2], pixel[1], pixel[0]);
                    Check(red > 245 && green < 10 && blue < 10,
                        $"D3DImage output RGB {pixel[2]},{pixel[1]},{pixel[0]} on {gpu.Adapter}");
                }
                finally { read.UnlockRect(); }
                checkedColor = true;
                typeof(MainWindow).GetMethod("ToggleFullscreen", flags)!.Invoke(main, null);
            };
            timer.Start();
            _ = task.ContinueWith(_ => loop.Continue = false);
            Dispatcher.PushFrame(loop);
            timer.Stop();
            task.GetAwaiter().GetResult();
            Console.WriteLine($"{label.Text} {label.ToolTip} {((TextBlock)main.FindName("Status")).Text}");
            Check(checkedColor && label.Text.Contains("GPU") && ((Image)main.FindName("Screen")).Source == null,
                "GPU playback and release");
            using var source = File.OpenRead(file);
            using var encrypted = new MemoryStream();
            var id = Guid.NewGuid();
            var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            SecureVideo.EncryptedVideoWriter.Write(source, encrypted, id, SecureVideo.VideoFormat.Mp4, key);
            using var reader = new SecureVideo.EncryptedVideoReader(encrypted, key, id);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
            var playback = new Playback { UseGpu = true };
            int accelerated = 0, software = 0;
            double failedTime = 0;
            playback.Run(reader, reader.Header.Format, (frame, time, _) =>
            {
                if (frame.TextureFrame != null)
                {
                    if (++accelerated == 3) playback.Seek(1);
                    if (accelerated == 6)
                    {
                        failedTime = time;
                        throw new GpuPlaybackException("test device removal");
                    }
                }
                else if (software++ == 0)
                {
                    Check(time >= 1 && Math.Abs(time - failedTime) < .1, "encrypted software resume at seek position");
                    Check(Math.Abs(red - frame.Pixels[2]) < 5 && Math.Abs(green - frame.Pixels[1]) < 5 &&
                        Math.Abs(blue - frame.Pixels[0]) < 5, "GPU/CPU color match");
                }
            }, Console.WriteLine, default);
            Check(accelerated == 6 && software > 3 && playback.GpuFallback == "test device removal", "device loss fallback");
        }
        finally { main.Close(); File.Delete(file); }
    }

    private static async Task TestRecognition()
    {
        var reader = new RecordingOcr();
        async Task<string> Sample(string value, bool isTitle = false)
        {
            // Keep the full title inside the sample at any desktop DPI.
            using var font = isTitle ? new System.Drawing.Font("Microsoft YaHei UI", 16f * 96 / 72, System.Drawing.GraphicsUnit.Pixel)
                : new System.Drawing.Font("Microsoft YaHei UI", 16);
            using var image = new System.Drawing.Bitmap(isTitle ? 340 : 300, 44);
            using var graphics = System.Drawing.Graphics.FromImage(image);
            graphics.Clear(System.Drawing.Color.FromArgb(29, 34, 41));
            graphics.DrawString(value, font, System.Drawing.Brushes.White, 4, 3);
            var result = isTitle ? await reader.RecognizeTitle(image) :
                value.Length < 7 ? await reader.RecognizeSpeed(image) : await reader.Recognize(image);
            Console.WriteLine($"OCR {value} => {result}");
            return result;
        }
        var title = await Sample("第一集 入门课程", true);
        Check(RecordingPlan.ParseTitle(title) == "第一集入门课程", "title preview recognizes title before recording");
        foreach (var sample in new[] { "第01集：怎么学？（上）", "《入门》：重点（一）", "1.1 基础知识：变量、常量" })
            Check(RecordingPlan.ParseTitle(await Sample(sample, true)) == sample, "title OCR punctuation " + sample);
        Check(RecordingOcr.SelectTitle("第 2 集 ： 变量常量", "第 2 集 ： 变量 、 常量") == "第2集：变量、常量" &&
              RecordingOcr.SelectTitle("第 2 集 ： 变量常量", "第 3 集 ： 变量 、 常量") == "第2集：变量常量",
            "contrast OCR can add punctuation only when text matches");
        var manualPlan = await reader.Scan(new(default, default, default, default, default), false, true,
            "手动录制", "10:00 / 40:00", "1.5×");
        Check(manualPlan.Duration == TimeSpan.FromMinutes(20), "manual values drive recording duration");
        var progress = await Sample("10:00 / 40:00");
        Check(RecordingPlan.Parse(title, progress, await Sample("2.0x")).Speed == 2, "2x OCR");
        Check(RecordingPlan.Parse(title, progress, await Sample("1.25×")).Speed == 1.25, "1.25x OCR");
        var speed = await Sample("1.5×");
        Check(RecordingPlan.ParseProgress(progress) == (600, 2400) && RecordingPlan.ParseSpeed(speed) == 1.5,
            "independent progress and speed recognition");
        Check(RecordingPlan.ParseProgress("45:30") == (null, 2730), "total-only progress preview");
        var plan = RecordingPlan.Parse(title, progress, speed);
        Check(plan.Duration == TimeSpan.FromMinutes(20) && plan.Title.Contains("入门"), "OCR title and remaining time");
        Check(RecordingPlan.Parse("A", "1:30:00", "2 倍速").Duration == TimeSpan.FromMinutes(45), "total at 2x");
        Check(RecordingPlan.Parse("A", "00：05 / 01：05", "0.5x").Duration == TimeSpan.FromMinutes(2), "half speed");
        foreach (var bad in new [] { "12:88", "10:00/09:00", "播放中", "" })
        {
            try { RecordingPlan.Parse("内容", bad, "1.5x"); throw new Exception("accepted " + bad); }
            catch (InvalidDataException) { }
        }
        var seen = new HashSet<string> { plan.Identity };
        var wait = TimeSpan.FromMilliseconds(50);
        Check(await RecordingPlan.NextAsync(() => Task.FromResult(plan), seen, default, wait) == null, "stop on repeat");
        var second = RecordingPlan.Parse("第二集", "00:05/15:05", "1.5x");
        var clock = Stopwatch.StartNew();
        var firstScan = TimeSpan.Zero;
        var next = await RecordingPlan.NextAsync(() =>
        {
            if (firstScan == TimeSpan.Zero) firstScan = clock.Elapsed;
            return Task.FromResult(second);
        }, seen, default);
        Check(firstScan.TotalMilliseconds >= 4990 && next == second && next.Duration == TimeSpan.FromMinutes(10),
            "first scan waits 5 seconds and recomputes duration");
        var queue = new Queue<RecordingPlan>([plan, second, second]);
        Check(await RecordingPlan.NextAsync(() => Task.FromResult(queue.Dequeue()), seen, default, wait) == second, "late change");
        int probes = 0;
        Check(await RecordingPlan.NextAsync(() => ++probes == 1 ? throw new InvalidDataException("ended") :
            Task.FromResult(second), seen, default, wait) == second, "ended progress while switching");
        using var cancel = new CancellationTokenSource(50);
        try { await RecordingPlan.NextAsync(() => throw new Exception("scan after stop"), seen, cancel.Token); throw new Exception("stop ignored"); }
        catch (OperationCanceledException) { Check(cancel.IsCancellationRequested, "stop during wait"); }
        var areas = new RecordingAreas(new(0,0,1600,900), new(10,20,800,400), new(30,40,100,30), default, default);
        Check(JsonSerializer.Deserialize<RecordingAreas>(JsonSerializer.Serialize(areas)) == areas, "ROI persistence");
    }

    private static async Task TestEncoder(nint handle)
    {
        await TestRecognition();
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
            Check(new RecordingPlan("20261226_009", null).FileName(tmp.FullName) == "20261226_009 (2).mp4", "OCR collision");
            Check(new RecordingPlan("课程:1/2?", null).FileName(tmp.FullName) == "课程：1／2？.mp4", "safe full-width punctuation");
            const string episode = "【第01集】《课程》：怎么学？（上）！";
            Check(RecordingPlan.Parse(episode, "", "").FileName(tmp.FullName) == episode + ".mp4",
                "full-width title punctuation survives filename generation");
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
