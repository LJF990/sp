using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SecureVideo.Player;

internal abstract class RecordingWindow : Window
{
    protected RecordingWindow()
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/Player;component/Theme.xaml", UriKind.Relative) });
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        FontSize = 14;
        ResizeMode = ResizeMode.NoResize;
        Background = (Brush)FindResource("SurfaceBrush");
        Foreground = (Brush)FindResource("TextBrush");
        ShowInTaskbar = false;
    }
}

internal sealed class RecordingMenu : UserControl
{
    public readonly CheckBox SystemSound = new() { Content = "系统声音", IsChecked = true, Margin = new(0, 0, 26, 0) };
    public readonly CheckBox Microphone = new() { Content = "麦克风" };
    private readonly CheckBox autoName = new() { Content = "识别标题并命名", Margin = new(0,0,20,0) };
    private readonly CheckBox autoTime = new() { Content = "识别进度和倍速" };
    private readonly CheckBox continuous = new() { Content = "连续录制 · 每集间隔 5 秒", Margin = new(0,10,0,0) };
    public event Action<bool>? StartRequested;
    public RecordingAreas Areas { get; private set; }
    public bool AutoName => autoName.IsChecked == true;
    public bool AutoTime => autoTime.IsChecked == true;
    public bool Continuous => continuous.IsChecked == true;
    public string? ManualProgress { get; private set; }
    public string? ManualSpeed { get; private set; }
    public bool UseTiming => AutoTime || ManualProgress != null || ManualSpeed != null;
    public string Folder { get; private set; }
    public string FileName { get; private set; } = "";

    public RecordingMenu(Window owner, string folder, RecordingAreas areas,
        Func<string, int, Func<Int32Rect, Task>, Task> pick, Action<RecordingAreas> saveAreas)
    {
        Folder = folder;
        Areas = areas;
        var panel = new StackPanel { Margin = new(0,0,10,8) };
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        panel.Children.Add(new TextBlock { Text = "录制声音", FontSize = 17, FontWeight = FontWeights.SemiBold });
        var audio = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 14, 0, 12) };
        audio.Children.Add(SystemSound);
        audio.Children.Add(Microphone);
        panel.Children.Add(audio);
        panel.Children.Add(new TextBlock
        {
            Text = "使用默认音频设备。即使只录一块区域，系统声音也会包含其他应用。两项都关闭可录制无声视频。",
            Foreground = (Brush)owner.FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap, FontSize = 13
        });
        var location = new DockPanel { Margin = new(0, 18, 0, 18) };
        var choose = new Button { Content = "更改目录", Margin = new(12, 0, 0, 0) };
        DockPanel.SetDock(choose, Dock.Right);
        location.Children.Add(choose);
        var path = new TextBlock { Text = folder, ToolTip = folder, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis };
        var name = new TextBox { ToolTip = "可直接修改，自动添加 .mp4 后缀" };
        var error = new TextBlock { Foreground = Brushes.Crimson, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        string suggested = "";
        name.TextChanged += (_, _) => error.Text = "";
        void SuggestName()
        {
            if (name.Text != suggested && !string.IsNullOrWhiteSpace(name.Text)) return;
            try { name.Text = suggested = RecordingName.Suggest(Folder, DateTime.Today); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException)
            {
                name.Clear();
                error.Text = "无法生成序号，请更改目录或手动输入名称。";
            }
        }
        SuggestName();
        string? titleSuggestion = null;
        string? nameBeforeTitle = null;
        void SetTitleSuggestion(string? title)
        {
            if (title == null)
            {
                if (titleSuggestion != null && name.Text == titleSuggestion)
                {
                    name.Text = nameBeforeTitle ?? "";
                    SuggestName();
                }
                titleSuggestion = nameBeforeTitle = null;
                return;
            }

            var file = new RecordingPlan(title, null).FileName(Folder);
            if (titleSuggestion == null || name.Text != titleSuggestion) nameBeforeTitle = name.Text;
            name.Text = titleSuggestion = Path.GetFileNameWithoutExtension(file);
        }
        if (areas.Valid(areas.Title) && areas.TitlePreview is { } savedTitle)
        {
            try { SetTitleSuggestion(savedTitle); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or ArgumentException)
            { error.Text = failure.Message; }
        }
        choose.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "选择录屏保存目录" };
            if (Directory.Exists(Folder)) picker.InitialDirectory = Folder;
            if (picker.ShowDialog(owner) != true) return;
            path.ToolTip = path.Text = Folder = picker.FolderName;
            error.Text = "";
            SuggestName();
        };
        location.Children.Add(path);
        panel.Children.Add(location);
        panel.Children.Add(new Label { Content = "视频名称", Target = name });
        var row = new DockPanel();
        var suffix = new TextBlock { Text = ".mp4", VerticalAlignment = VerticalAlignment.Center, Margin = new(8,0,0,0) };
        DockPanel.SetDock(suffix, Dock.Right);
        row.Children.Add(suffix);
        row.Children.Add(name);
        panel.Children.Add(row);
        error.Margin = new(0,4,0,10);
        var switches = new StackPanel { Orientation = Orientation.Horizontal };
        switches.Children.Add(autoName);
        switches.Children.Add(autoTime);
        panel.Children.Add(new TextBlock { Text = "自动录制", FontWeight = FontWeights.SemiBold, Margin = new(0,4,0,10) });
        panel.Children.Add(switches);
        panel.Children.Add(continuous);
        var regions = new StackPanel { Margin = new(0,12,0,0) };
        panel.Children.Add(regions);
        void SaveAreas()
        {
            try { saveAreas(Areas); error.Text = ""; }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            { error.Text = "无法保存框选位置：" + failure.Message; }
        }

        void AddRegion(string label, string hint, int minimum, Func<RecordingAreas, Int32Rect> getRegion,
            Func<RecordingAreas, Int32Rect, string?, RecordingAreas> update,
            Func<RecordingOcr, Int32Rect, Task<string>>? recognize = null, string? lastResult = null,
            Action<string?>? updateName = null, Action<string?>? setManual = null)
        {
            var line = new Grid { Margin = new(0, 0, 0, 6) };
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labelText = new Label { Content = label, Padding = new(0), VerticalAlignment = VerticalAlignment.Center };
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 0, 10, 0),
                Foreground = (Brush)owner.FindResource("MutedBrush") };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var button = new Button { ToolTip = hint, MinHeight = 32, Padding = new(9, 4, 9, 4) };
            var cancel = new Button { Content = "取消框选", MinHeight = 32, Padding = new(9, 4, 9, 4),
                Margin = new(6, 0, 0, 0) };
            actions.Children.Add(button);
            actions.Children.Add(cancel);

            string? recognizedValue = lastResult ?? (areas.Valid(getRegion(areas)) ? "选区已保存，重新框选可查看当前结果。" : null);
            TextBox? preview = setManual == null ? null : new TextBox
            {
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 32,
                Margin = new(0, 0, 0, 10),
                ToolTip = "可直接修改。手动输入用于本次录制的第一段，清空后使用选区识别。",
                Text = recognizedValue ?? "",
                Visibility = areas.Valid(getRegion(areas)) ? Visibility.Visible : Visibility.Collapsed
            };
            var titleFeedback = updateName == null ? null : new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Foreground = (Brush)owner.FindResource("MutedBrush"),
                Margin = new(0, 0, 0, 8), Visibility = Visibility.Collapsed
            };
            bool updatingPreview = false;
            void CollapseEditor()
            {
                setManual?.Invoke(null);
                ShowFeedback(null);
                error.Text = "";
                button.Focus();
            }
            if (preview != null)
            {
                labelText.Target = preview;
                labelText.Cursor = Cursors.Hand;
                bool collapsedOnFirstClick = false;
                labelText.MouseLeftButtonDown += (_, e) =>
                {
                    if (e.ClickCount != 1) return;
                    collapsedOnFirstClick = preview.Visibility == Visibility.Visible;
                    if (!collapsedOnFirstClick) return;
                    CollapseEditor();
                    e.Handled = true;
                };
                labelText.MouseDoubleClick += (_, e) =>
                {
                    if (e.ChangedButton != MouseButton.Left) return;
                    e.Handled = true;
                    // A double-click on an open editor already closed it on the first press.
                    if (collapsedOnFirstClick) { collapsedOnFirstClick = false; return; }
                    if (preview.Visibility == Visibility.Visible) { CollapseEditor(); return; }
                    ShowFeedback(recognizedValue ?? "");
                    preview.Focus();
                    preview.SelectAll();
                };
                preview.TextChanged += (_, _) =>
                {
                    if (updatingPreview) return;
                    setManual?.Invoke(string.IsNullOrWhiteSpace(preview.Text) ? null : preview.Text.Trim());
                    error.Text = "";
                };
            }
            else if (updateName != null)
            {
                labelText.Target = name;
                labelText.ToolTip = "双击可修改视频名称";
                labelText.Cursor = Cursors.Hand;
                labelText.MouseDoubleClick += (_, e) =>
                {
                    name.Focus();
                    name.SelectAll();
                    e.Handled = true;
                };
            }

            void RefreshRegion()
            {
                var rect = getRegion(Areas);
                bool selected = Areas.Valid(rect);
                bool expanded = preview?.Visibility == Visibility.Visible;
                if (preview != null)
                    labelText.ToolTip = expanded ? "单击收起并撤销手动输入，保留框选位置" : "双击可手动输入";
                status.Text = selected ? $"{rect.Width} × {rect.Height}" : expanded ? "手动输入" : "未框选";
                button.Content = selected ? "重新框选" : "框选";
                System.Windows.Automation.AutomationProperties.SetName(button, $"{button.Content}{label}");
                cancel.Content = selected ? "取消框选" : "收起";
                System.Windows.Automation.AutomationProperties.SetName(cancel, $"{cancel.Content}{label}");
                cancel.Visibility = selected || expanded ? Visibility.Visible : Visibility.Collapsed;
            }

            void ShowFeedback(string? message)
            {
                if (preview != null)
                {
                    updatingPreview = true;
                    preview.Text = message ?? "";
                    preview.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
                    updatingPreview = false;
                    RefreshRegion();
                }
                if (titleFeedback != null)
                {
                    titleFeedback.Text = message ?? "";
                    titleFeedback.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
                }
            }

            cancel.Click += (_, _) =>
            {
                if (!Areas.Valid(getRegion(Areas)))
                {
                    CollapseEditor();
                    return;
                }
                recognizedValue = null;
                Areas = update(Areas, default, null);
                setManual?.Invoke(null);
                RefreshRegion();
                ShowFeedback(null);
                updateName?.Invoke(null);
                SaveAreas();
            };

            button.Click += async (_, _) =>
            {
                actions.IsEnabled = false;
                try
                {
                    await pick(hint, minimum, async rect =>
                    {
                        Areas = update(Areas, rect, null);
                        recognizedValue = null;
                        setManual?.Invoke(null);
                        RefreshRegion();
                        if (recognize != null)
                        {
                            ShowFeedback("正在识别…");
                            try
                            {
                                string result = await recognize(new RecordingOcr(), rect);
                                updateName?.Invoke(result);
                                Areas = update(Areas, rect, result);
                                recognizedValue = result;
                                ShowFeedback(updateName == null ? result : null);
                            }
                            catch (Exception failure)
                            {
                                updateName?.Invoke(null);
                                ShowFeedback(failure.Message);
                            }
                        }
                        SaveAreas();
                    });
                }
                catch (Exception failure) { error.Text = failure.Message; }
                finally { actions.IsEnabled = true; }
            };

            RefreshRegion();
            Grid.SetColumn(status, 1);
            Grid.SetColumn(actions, 2);
            line.Children.Add(labelText);
            line.Children.Add(status);
            line.Children.Add(actions);
            regions.Children.Add(line);
            if (preview != null)
            {
                System.Windows.Automation.AutomationProperties.SetName(preview, label + "识别结果");
                regions.Children.Add(preview);
            }
            if (titleFeedback != null) regions.Children.Add(titleFeedback);
        }

        AddRegion("录制画面", "录制画面", 32, a => a.Video, (a, r, _) => a with { Video = r });
        AddRegion("视频标题", "视频标题（含集数）", 8, a => a.Title,
            (a, r, result) => a with { Title = r, TitlePreview = result },
            (ocr, rect) => ocr.PreviewTitle(rect), updateName: SetTitleSuggestion);
        AddRegion("进度／总时长", "当前进度 / 总时长，或单独选总时长", 8, a => a.Progress,
            (a, r, result) => a with { Progress = r, ProgressPreview = result },
            (ocr, rect) => ocr.PreviewProgress(rect), areas.ProgressPreview, setManual: value => ManualProgress = value);
        AddRegion("播放倍速", "播放倍速，例如 1.5×", 8, a => a.Speed,
            (a, r, result) => a with { Speed = r, SpeedPreview = result },
            (ocr, rect) => ocr.PreviewSpeed(rect), areas.SpeedPreview, setManual: value => ManualSpeed = value);
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = (Brush)owner.FindResource("MutedBrush"),
            Margin = new(0,10,0,8), FontSize = 13 };
        panel.Children.Add(note);
        void Update()
        {
            if (Continuous) autoName.IsChecked = autoTime.IsChecked = true;
            autoName.IsEnabled = autoTime.IsEnabled = !Continuous;
            error.Text = "";
            note.Text = Continuous ? "请在源播放器开启自动切集。保持标题、进度和倍速可见。未检测到新一集时自动结束。" :
                AutoTime ? "录制时长 = 剩余时长 ÷ 倍速。仅框选总时长时按从头播放计算。" :
                AutoName ? "开始前框选视频标题，名称重复时自动添加序号。" : "每个框选位置单独保存，可随时重选。";
        }
        continuous.Click += (_, _) => Update();
        autoName.Click += (_, _) => Update();
        autoTime.Click += (_, _) => Update();
        Update();
        void Start(bool regionMode)
        {
            bool explicitName = !string.IsNullOrWhiteSpace(name.Text) && name.Text != suggested && name.Text != titleSuggestion;
            var missing = new List<string>();
            if (regionMode && !Areas.Valid(Areas.Video)) missing.Add("录制画面");
            if (AutoName && (Continuous || !explicitName) && !Areas.Valid(Areas.Title)) missing.Add("视频标题");
            if (UseTiming && (Continuous || ManualProgress == null) && !Areas.Valid(Areas.Progress))
                missing.Add(Continuous ? "进度／总时长" : "进度／总时长（或双击标签输入）");
            if (UseTiming && (Continuous || ManualSpeed == null) && !Areas.Valid(Areas.Speed))
                missing.Add(Continuous ? "播放倍速" : "播放倍速（或双击标签输入）");
            if (missing.Count > 0)
            {
                error.Text = "请先框选" + string.Join("、", missing) + "。";
                return;
            }
            try
            {
                if (ManualProgress != null && ManualSpeed != null)
                    RecordingPlan.Parse("视频", ManualProgress, ManualSpeed);
                else if (ManualProgress != null) RecordingPlan.ParseProgress(ManualProgress);
                else if (ManualSpeed != null) RecordingPlan.ParseSpeed(ManualSpeed);
                FileName = AutoName && !explicitName ? "" : RecordingName.Validate(Folder, name.Text);
            }
            catch (InvalidDataException ex)
            {
                error.Text = ex.Message;
                return;
            }
            catch (ArgumentException ex)
            {
                error.Text = ex.Message;
                name.Focus();
                name.SelectAll();
                return;
            }
            StartRequested?.Invoke(regionMode);
        }
        panel.Children.Add(new TextBlock { Text = "录制当前显示器 · MP4 · 播放器窗口受录屏保护",
            Foreground = (Brush)owner.FindResource("MutedBrush"), FontSize = 13 });
        var buttons = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new(0, 12, 0, 0) };
        var full = new Button { Content = "开始全屏录制", Style = (Style)owner.FindResource("PrimaryButton"), Margin = new(0, 0, 5, 0) };
        full.Click += (_, _) => Start(false);
        var region = new Button { Content = "开始区域录制", Margin = new(5, 0, 0, 0) };
        region.Click += (_, _) => Start(true);
        buttons.Children.Add(full);
        buttons.Children.Add(region);
        panel.Children.Add(buttons);
        panel.Children.Add(error);
    }
}

internal sealed class RegionPicker : RecordingWindow
{
    private readonly Int32Rect monitor;
    private readonly RectangleGeometry hole = new();
    private readonly TextBlock hint = new() { Margin = new(14, 8, 14, 8), Text = "按住左键拖动框选，松开确认 · Esc 取消" };
    private readonly string purpose;
    private Point? start;
    public Int32Rect Area { get; private set; }

    public RegionPicker(Int32Rect monitor, DpiScale dpi, string label = "录制画面", int minimum = 32)
    {
        hint.Text = $"请框选{label} · 拖动选择，Esc 取消";
        purpose = label;
        this.monitor = monitor;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        Cursor = Cursors.Cross;
        Left = monitor.X / dpi.DpiScaleX;
        Top = monitor.Y / dpi.DpiScaleY;
        Width = monitor.Width / dpi.DpiScaleX;
        Height = monitor.Height / dpi.DpiScaleY;
        var root = new Grid { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
        Content = root;
        var outer = new RectangleGeometry();
        SizeChanged += (_, e) => outer.Rect = new Rect(e.NewSize);
        root.Children.Add(new System.Windows.Shapes.Path
        {
            Data = new CombinedGeometry(GeometryCombineMode.Exclude, outer, hole),
            Fill = new SolidColorBrush(Color.FromArgb(115, 10, 14, 24))
        });
        root.Children.Add(new System.Windows.Shapes.Path { Data = hole, Stroke = (Brush)FindResource("AccentBrush"), StrokeThickness = 2 });
        root.Children.Add(new Border { Background = (Brush)FindResource("SurfaceBrush"), CornerRadius = new(8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new(0, 24, 0, 0), Child = hint });
        MouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(this);
            CaptureMouse();
        };
        MouseMove += (_, e) => Update(e.GetPosition(this));
        MouseLeftButtonUp += (_, e) =>
        {
            if (start is null) return;
            Update(e.GetPosition(this));
            start = null;
            ReleaseMouseCapture();
            if (Area.Width >= minimum && Area.Height >= minimum) DialogResult = true;
            else hint.Text = $"选区至少需要 {minimum} × {minimum} 像素，请重新拖动 · Esc 取消";
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
        MouseRightButtonDown += (_, _) => DialogResult = false;
    }

    private void Update(Point end)
    {
        if (start is not { } origin) return;
        var rect = Rect.Intersect(new Rect(origin, end), new Rect(RenderSize));
        if (rect.IsEmpty) return;
        hole.Rect = rect;
        double x = monitor.Width / ActualWidth, y = monitor.Height / ActualHeight;
        Area = new Int32Rect(monitor.X + (int)(rect.Left * x), monitor.Y + (int)(rect.Top * y),
            (int)(rect.Width * x) & ~1, (int)(rect.Height * y) & ~1);
        hint.Text = $"{Area.Width} × {Area.Height} 像素 · 松开确认{purpose} · Esc 取消";
    }
}

internal sealed class RecordingBar : RecordingWindow
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch elapsed = new();
    private readonly TextBlock time = new() { Text = "00:00:00", FontFamily = new FontFamily("Consolas"),
        VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 12, 0) };

    private readonly TextBlock caption = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(8,0,0,0),
        MaxWidth = 190, TextTrimming = TextTrimming.CharacterEllipsis };
    private TimeSpan? duration;
    public void Begin(string name, TimeSpan? limit)
    {
        caption.Text = name;
        caption.ToolTip = name;
        duration = limit;
        elapsed.Restart();
        Refresh();
    }

    private void Refresh()
    {
        var value = duration is { } limit ? limit - elapsed.Elapsed : elapsed.Elapsed;
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        time.Text = $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    public RecordingBar(Int32Rect monitor, DpiScale dpi, CancellationTokenSource stop)
    {
        Title = "正在录屏";
        WindowStyle = WindowStyle.None;
        Topmost = true;
        ShowActivated = false;
        Width = 422;
        Height = 50;
        Left = (monitor.X + monitor.Width) / dpi.DpiScaleX - Width - 24;
        Top = monitor.Y / dpi.DpiScaleY + 24;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        Content = panel;
        panel.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Brushes.Crimson, Width = 10, Height = 10 });
        panel.Children.Add(caption);
        panel.Children.Add(time);
        var button = new Button { Content = "停止录制", Foreground = Brushes.Crimson };
        button.Click += (_, _) => { button.IsEnabled = false; button.Content = "保存中…"; stop.Cancel(); };
        panel.Children.Add(button);
        MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        SourceInitialized += (_, _) => Security.ProtectWindow(new WindowInteropHelper(this).Handle);
        timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { elapsed.Start(); timer.Start(); };
        Closed += (_, _) => { timer.Stop(); stop.Cancel(); };
    }
}
