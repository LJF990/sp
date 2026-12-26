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

internal sealed class RecordingMenu : RecordingWindow
{
    public readonly CheckBox SystemSound = new() { Content = "系统声音", IsChecked = true, Margin = new(0, 0, 26, 0) };
    public readonly CheckBox Microphone = new() { Content = "麦克风" };
    public bool SelectRegion { get; private set; }
    public string Folder { get; private set; }
    public string FileName { get; private set; } = "";

    public RecordingMenu(Window owner, string folder)
    {
        Owner = owner;
        Folder = folder;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = "录制屏幕";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        var panel = new StackPanel { Margin = new(22) };
        Content = panel;
        panel.Children.Add(new TextBlock { Text = "录制声音", FontSize = 17, FontWeight = FontWeights.SemiBold });
        var audio = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 14, 0, 12) };
        audio.Children.Add(SystemSound);
        audio.Children.Add(Microphone);
        panel.Children.Add(audio);
        panel.Children.Add(new TextBlock
        {
            Text = "使用默认音频设备。即使只录一块区域，系统声音也会包含其他应用。两项都关闭可录制无声视频。",
            Foreground = (Brush)FindResource("MutedBrush"), TextWrapping = TextWrapping.Wrap, FontSize = 13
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
        choose.Click += (_, _) =>
        {
            var picker = new OpenFolderDialog { Title = "选择录屏保存目录" };
            if (Directory.Exists(Folder)) picker.InitialDirectory = Folder;
            if (picker.ShowDialog(this) != true) return;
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
        panel.Children.Add(error);
        void Start(bool regionMode)
        {
            try { FileName = RecordingName.Validate(Folder, name.Text); }
            catch (ArgumentException ex)
            {
                error.Text = ex.Message;
                name.Focus();
                name.SelectAll();
                return;
            }
            SelectRegion = regionMode;
            DialogResult = true;
        }
        panel.Children.Add(new TextBlock { Text = "录制当前显示器 · MP4 · 播放器窗口受录屏保护",
            Foreground = (Brush)FindResource("MutedBrush"), FontSize = 13 });
        var buttons = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new(0, 12, 0, 0) };
        var full = new Button { Content = "开始全屏录制", Style = (Style)FindResource("PrimaryButton"), Margin = new(0, 0, 5, 0) };
        full.Click += (_, _) => Start(false);
        var region = new Button { Content = "框选区域（ROI）", Margin = new(5, 0, 0, 0) };
        region.Click += (_, _) => Start(true);
        buttons.Children.Add(full);
        buttons.Children.Add(region);
        panel.Children.Add(buttons);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) DialogResult = false; };
    }
}

internal sealed class RegionPicker : RecordingWindow
{
    private readonly Int32Rect monitor;
    private readonly RectangleGeometry hole = new();
    private readonly TextBlock hint = new() { Margin = new(14, 8, 14, 8), Text = "按住左键拖动框选，松开开始录制 · Esc 取消" };
    private Point? start;
    public Int32Rect Area { get; private set; }

    public RegionPicker(Int32Rect monitor, DpiScale dpi)
    {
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
            if (Area.Width >= 32 && Area.Height >= 32) DialogResult = true;
            else hint.Text = "选区至少需要 32 × 32 像素，请重新拖动 · Esc 取消";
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
        hint.Text = $"{Area.Width} × {Area.Height} 像素 · 松开开始录制 · Esc 取消";
    }
}

internal sealed class RecordingBar : RecordingWindow
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch elapsed = new();
    private readonly TextBlock time = new() { Text = "00:00:00", FontFamily = new FontFamily("Consolas"),
        VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 0, 12, 0) };

    public RecordingBar(Int32Rect monitor, DpiScale dpi, CancellationTokenSource stop)
    {
        Title = "正在录屏";
        WindowStyle = WindowStyle.None;
        Topmost = true;
        ShowActivated = false;
        Width = 210;
        Height = 50;
        Left = (monitor.X + monitor.Width) / dpi.DpiScaleX - Width - 24;
        Top = monitor.Y / dpi.DpiScaleY + 24;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        Content = panel;
        panel.Children.Add(new System.Windows.Shapes.Ellipse { Fill = Brushes.Crimson, Width = 10, Height = 10 });
        panel.Children.Add(time);
        var button = new Button { Content = "停止录制", Foreground = Brushes.Crimson };
        button.Click += (_, _) => { button.IsEnabled = false; button.Content = "保存中…"; stop.Cancel(); };
        panel.Children.Add(button);
        MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
        SourceInitialized += (_, _) => Security.ProtectWindow(new WindowInteropHelper(this).Handle);
        timer.Tick += (_, _) => time.Text = elapsed.Elapsed.ToString(@"hh\:mm\:ss");
        Loaded += (_, _) => { elapsed.Start(); timer.Start(); };
        Closed += (_, _) => { timer.Stop(); stop.Cancel(); };
    }
}
