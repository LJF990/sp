using Android.App;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using Orientation = Android.Widget.Orientation;

namespace SecureVideo.Mobile;

public sealed partial class MainActivity
{
    private static readonly Color Ink = Color.Rgb(249, 246, 243);
    private static readonly Color Muted = Color.Rgb(197, 190, 186);
    private static readonly Color Accent = Color.Rgb(255, 160, 145);
    private static readonly Color Tint = Color.Rgb(73, 47, 45);
    private static readonly Color Stage = Color.Rgb(24, 23, 22);
    private static readonly Color Panel = Color.Rgb(42, 39, 38);
    private static readonly float[] Speeds = [0.5f, 0.75f, 1, 1.25f, 1.5f, 1.75f, 2];

    private LinearLayout root = null!, header = null!, controls = null!, library = null!;
    private FrameLayout canvas = null!, stage = null!, libraryOverlay = null!;
    private SurfaceView screen = null!;
    private TextView episode = null!, title = null!, detail = null!, status = null!, time = null!, emptyStage = null!;
    private Button playPause = null!, stopButton = null!, zoomButton = null!, fullscreenButton = null!;
    private Button episodesButton = null!, speedButton = null!, accountButton = null!;
    private SeekBar progress = null!;
    private ListView list = null!;
    private TextView emptyList = null!;
    private bool fullscreen, fill, seeking, titleExpanded;
    private float speed = 1;
    private int videoWidth, videoHeight;

    private void BuildInterface()
    {
        root = Column();
        root.SetBackgroundColor(Stage);
        root.SetOnApplyWindowInsetsListener(new SafeArea(this));
        SetContentView(root);
        ApplySystemBars();

        canvas = new FrameLayout(this);
        root.AddView(canvas, new LinearLayout.LayoutParams(-1, 0, 1));
        var playerView = Column();
        canvas.AddView(playerView, new FrameLayout.LayoutParams(-1, -1));

        header = Row();
        header.SetGravity(GravityFlags.CenterVertical);
        header.SetPadding(Dp(12), 0, Dp(12), 0);
        var back = ActionButton("‹", GoBack);
        back.TextSize = 28;
        back.ContentDescription = "返回";
        header.AddView(back, new LinearLayout.LayoutParams(Dp(44), Dp(44)));
        episode = Label("视频播放器", 19, Ink, true);
        episode.SetSingleLine();
        episode.Ellipsize = TextUtils.TruncateAt.End;
        header.AddView(episode, new LinearLayout.LayoutParams(0, -2, 1) { LeftMargin = Dp(8), RightMargin = Dp(6) });
        speedButton = ActionButton("1×", ShowSpeedMenu);
        speedButton.ContentDescription = "播放倍速，当前 1 倍";
        speedButton.Enabled = false;
        header.AddView(speedButton, new LinearLayout.LayoutParams(Dp(68), Dp(44)));
        accountButton = ActionButton("登录", () =>
        {
            if (member == null) AccountLogin();
            else ShowAuthorizationMenu();
        });
        accountButton.SetTextColor(Accent);
        header.AddView(accountButton, new LinearLayout.LayoutParams(Dp(64), Dp(44)) { LeftMargin = Dp(6) });
        var more = ActionButton("⋮", ShowOptions);
        more.TextSize = 23;
        more.ContentDescription = "更多选项";
        header.AddView(more, new LinearLayout.LayoutParams(Dp(44), Dp(44)) { LeftMargin = Dp(6) });
        playerView.AddView(header, new LinearLayout.LayoutParams(-1, Dp(56)));

        stage = new FrameLayout(this);
        stage.SetClipChildren(true);
        screen = new SurfaceView(this);
        screen.Holder!.AddCallback(new DisplaySurface(this));
        stage.AddView(screen, new FrameLayout.LayoutParams(-1, -1, GravityFlags.Center));
        emptyStage = Label("选择视频开始播放", 17, Muted, true);
        emptyStage.Gravity = GravityFlags.Center;
        stage.AddView(emptyStage, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Center));
        stage.LayoutChange += (_, _) => ResizeVideoSurface();
        stage.Click += (_, _) =>
        {
            if (fullscreen && prepared) ShowOverlay(overlay.Visibility != ViewStates.Visible);
            else if (prepared) TogglePlayback();
            else if (playing is null) Browse(PickMedia);
        };
        playerView.AddView(stage, new LinearLayout.LayoutParams(-1, 0, 1));

        controls = Column();
        controls.SetBackgroundColor(Stage);
        controls.SetPadding(Dp(16), Dp(3), Dp(16), Dp(8));
        playerView.AddView(controls, new LinearLayout.LayoutParams(-1, -2));
        var viewing = Row();
        viewing.SetGravity(GravityFlags.Center);
        playPause = ActionButton("播放", TogglePlayback);
        stopButton = ActionButton("停止", () =>
        {
            StopPlayback();
            SetStatus("已停止播放");
        });
        zoomButton = ActionButton("填满", ToggleZoom);
        fullscreenButton = ActionButton("全屏观看", () => SetFullscreen(!fullscreen), true);
        foreach (var button in new[] { playPause, stopButton, zoomButton, fullscreenButton })
            viewing.AddView(button, new LinearLayout.LayoutParams(0, Dp(44), button == fullscreenButton ? 1.55f : 1)
            { LeftMargin = viewing.ChildCount == 0 ? 0 : Dp(6) });
        controls.AddView(viewing, new LinearLayout.LayoutParams(-1, -2) { BottomMargin = Dp(8) });

        var metadata = Row();
        title = Label("未选择视频", 16, Ink, true);
        title.SetMinHeight(Dp(32));
        title.Gravity = GravityFlags.CenterVertical;
        title.Click += (_, _) =>
        {
            if (currentItem != null) SetTitleExpanded(!titleExpanded);
        };
        time = Label("00:00 / 00:00", 12, Muted);
        metadata.AddView(title, new LinearLayout.LayoutParams(0, -2, 1) { RightMargin = Dp(8) });
        metadata.AddView(time);
        metadata.SetGravity(GravityFlags.CenterVertical);
        controls.AddView(metadata);
        detail = Label("", 12, Muted);
        detail.Click += (_, _) => ShowVideoInfo();
        detail.Visibility = ViewStates.Gone;
        controls.AddView(detail);

        status = Label("支持 MP4、MKV、加密视频和 ZIP", 12, Muted);
        status.SetMaxLines(3);
        status.AccessibilityLiveRegion = AccessibilityLiveRegion.Polite;
        controls.AddView(status, new LinearLayout.LayoutParams(-1, -2) { TopMargin = Dp(3) });

        progress = new SeekBar(this) { Enabled = false, Max = 1, ContentDescription = "播放进度" };
        progress.ProgressTintList = progress.ThumbTintList = ColorStateList.ValueOf(Ink);
        progress.ProgressBackgroundTintList = ColorStateList.ValueOf(Color.Rgb(88, 82, 79));
        progress.StartTrackingTouch += (_, _) => seeking = true;
        progress.ProgressChanged += (_, e) =>
        {
            if (e.FromUser && prepared)
            {
                UpdateTime(e.Progress, progress.Max);
                if (!seeking) SeekTo(e.Progress);
            }
        };
        progress.StopTrackingTouch += (_, _) =>
        {
            seeking = false;
            SeekTo(progress.Progress);
            RestartOverlayTimer();
        };
        controls.AddView(progress, new LinearLayout.LayoutParams(-1, Dp(32)));

        var bottom = Row();
        episodesButton = ActionButton("选集 · 0 个视频  ⌃", () => SetLibraryVisible(true));
        episodesButton.Gravity = GravityFlags.CenterVertical | GravityFlags.Left;
        bottom.AddView(episodesButton, new LinearLayout.LayoutParams(0, Dp(48), 1));
        bottom.AddView(ActionButton("＋ 添加视频", () => Browse(PickMedia)),
            new LinearLayout.LayoutParams(-2, Dp(48)) { LeftMargin = Dp(8) });
        controls.AddView(bottom);

        BuildFullscreenControls();
        BuildLibrary();
        ResetControls();
        LayoutForOrientation();
    }

    private void SetTitleExpanded(bool expanded)
    {
        titleExpanded = expanded;
        title.ScrollTo(0, 0);
        title.SetMaxLines(expanded ? (Resources!.Configuration!.Orientation == Android.Content.Res.Orientation.Landscape ? 2 : 4) : 1);
        title.Ellipsize = expanded ? null : TextUtils.TruncateAt.End;
        title.MovementMethod = expanded ? Android.Text.Method.ScrollingMovementMethod.Instance : null;
        title.Clickable = currentItem != null;
        title.TooltipText = currentItem == null ? null : expanded ? "点按收起标题" : "点按查看完整标题";
    }

    private void BuildLibrary()
    {
        libraryOverlay = new FrameLayout(this) { Visibility = ViewStates.Gone };
        libraryOverlay.SetBackgroundColor(Color.Argb(160, 0, 0, 0));
        libraryOverlay.Click += (_, _) => SetLibraryVisible(false);
        canvas.AddView(libraryOverlay, new FrameLayout.LayoutParams(-1, -1));

        library = Column();
        library.Clickable = true;
        library.Background = Shape(Panel, 16);
        library.SetPadding(Dp(12), Dp(12), Dp(12), Dp(8));
        libraryOverlay.AddView(library, new FrameLayout.LayoutParams(-1, Dp(340), GravityFlags.Bottom));
        var libraryHeader = Row();
        libraryHeader.SetGravity(GravityFlags.CenterVertical);
        libraryHeader.AddView(Label("选集", 19, Ink, true), new LinearLayout.LayoutParams(0, -2, 1));
        libraryHeader.AddView(ActionButton("关闭", () => SetLibraryVisible(false)), new LinearLayout.LayoutParams(-2, Dp(44)));
        library.AddView(libraryHeader, new LinearLayout.LayoutParams(-1, -2) { BottomMargin = Dp(8) });

        var listArea = new FrameLayout(this);
        emptyList = Label("还没有视频", 14, Muted);
        emptyList.Gravity = GravityFlags.Center;
        listArea.AddView(emptyList, new FrameLayout.LayoutParams(-1, -1));
        list = new ListView(this) { DividerHeight = 1, ChoiceMode = ChoiceMode.Single };
        list.Adapter = new VideoListAdapter(this);
        list.ItemClick += async (_, e) =>
        {
            if (e.Position < 0 || e.Position >= items.Count) return;
            SetLibraryVisible(false);
            await Play(items[e.Position]);
        };
        listArea.AddView(list, new FrameLayout.LayoutParams(-1, -1));
        library.AddView(listArea, new LinearLayout.LayoutParams(-1, 0, 1));
        var add = ActionButton("＋ 添加视频", () =>
        {
            SetLibraryVisible(false);
            Browse(PickMedia);
        }, true);
        library.AddView(add, new LinearLayout.LayoutParams(-1, Dp(46)) { TopMargin = Dp(8) });
    }

    private void SetLibraryVisible(bool visible)
    {
        if (visible)
        {
            var height = canvas.Height > 0 ? Math.Min(canvas.Height, Math.Max(Dp(200), canvas.Height * 3 / 5)) : Dp(340);
            library.LayoutParameters = new FrameLayout.LayoutParams(-1, height, GravityFlags.Bottom);
        }
        libraryOverlay.Visibility = visible ? ViewStates.Visible : ViewStates.Gone;
        if (!visible) RestartOverlayTimer();
    }

    private void GoBack() => OnBackPressed();

    private int Dp(int value) => (int)(value * Resources!.DisplayMetrics!.Density + .5f);

    private LinearLayout Column() => new(this) { Orientation = Orientation.Vertical };
    private LinearLayout Row() => new(this) { Orientation = Orientation.Horizontal };

    private TextView Label(string text, int size, Color color, bool bold = false)
    {
        var label = new TextView(this) { Text = text, TextSize = size };
        label.SetTextColor(color);
        if (bold) label.SetTypeface(Typeface.Default, TypefaceStyle.Bold);
        return label;
    }

    private GradientDrawable Shape(Color color, int radius)
    {
        var shape = new GradientDrawable();
        shape.SetColor(color);
        shape.SetCornerRadius(Dp(radius));
        return shape;
    }

    private Button ActionButton(string label, Action click, bool primary = false)
    {
        var button = new Button(this) { Text = label, TextSize = 14 };
        button.SetAllCaps(false);
        button.SetSingleLine(true);
        button.SetMinWidth(0);
        button.SetMinimumWidth(0);
        button.SetPadding(Dp(10), 0, Dp(10), 0);
        button.SetTextColor(primary ? Stage : Ink);
        button.Background = new RippleDrawable(ColorStateList.ValueOf(Color.Argb(45, 255, 255, 255)),
            Shape(primary ? Accent : Panel, 10), null);
        button.Click += (_, _) => click();
        return button;
    }

    private static string SpeedLabel(float value) =>
        value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";

    private void ShowSpeedMenu()
    {
        if (!prepared) return;
        new AlertDialog.Builder(this).SetTitle("播放倍速")!.SetSingleChoiceItems(
            Speeds.Select(SpeedLabel).ToArray(), Array.IndexOf(Speeds, speed), (sender, e) =>
            {
                var choice = Speeds[e.Which];
                if (TrySetPlaybackSpeed(choice))
                {
                    speed = choice;
                    speedButton.Text = SpeedLabel(speed);
                    speedButton.ContentDescription = $"播放倍速，当前 {speed:0.##} 倍";
                    fullSpeed.Text = speed == 1 ? "倍速" : SpeedLabel(speed);
                    RestartOverlayTimer();
                }
                (sender as AlertDialog)?.Dismiss();
            })!.Show();
    }

    private void ShowOptions()
    {
        new AlertDialog.Builder(this).SetTitle("更多选项")!.SetItems(
            ["添加视频 / ZIP", "授权设置"], (_, e) =>
            {
                if (e.Which == 0) Browse(PickMedia);
                else ShowAuthorizationMenu();
            })!.Show();
    }

    private void SetStatus(string message)
    {
        status.Text = message;
        if (fullscreen) Toast.MakeText(this, message, ToastLength.Short)?.Show();
    }

    private void ShowAuthorizationMenu()
    {
        string caption = member == null ? "离线授权" : $"{member.Name} · {member.Remaining}";
        new AlertDialog.Builder(this).SetTitle(caption)!.SetItems(
            [member == null ? "离线账号登录" : "退出离线账号", "导入离线授权", "导出设备申请", "修改播放密码"], (_, e) =>
            {
                switch (e.Which)
                {
                    case 0: AccountLogin(); break;
                    case 1: Browse(PickConfig); break;
                    case 2: ExportDevice(); break;
                    case 3: ChangePlaybackPassword(); break;
                }
            })!.Show();
    }

    private void UpdateVideoList()
    {
        episodesButton.Text = $"选集 · {items.Count} 个视频  ⌃";
        int selected = currentItem is null ? -1 : items.IndexOf(currentItem);
        episode.Text = selected < 0 ? "视频播放器" : $"第 {selected + 1} 集";
        fullTitle.Text = currentItem == null ? "视频播放器" : System.IO.Path.GetFileNameWithoutExtension(currentItem.Name);
        nextButton.Enabled = selected >= 0 && selected + 1 < items.Count;
        nextButton.Alpha = nextButton.Enabled ? 1f : .45f;
        emptyList.Visibility = items.Count == 0 ? ViewStates.Visible : ViewStates.Gone;
        list.Visibility = items.Count == 0 ? ViewStates.Gone : ViewStates.Visible;
        ((VideoListAdapter)list.Adapter!).NotifyDataSetChanged();
        list.ClearChoices();
        if (selected >= 0) list.SetItemChecked(selected, true);
    }

    private sealed class VideoListAdapter(MainActivity host) : BaseAdapter<MediaItem>
    {
        public override int Count => host.items.Count;
        public override MediaItem this[int position] => host.items[position];
        public override Java.Lang.Object GetItem(int position) => new Java.Lang.String(this[position].Name);
        public override long GetItemId(int position) => position;
        public override View GetView(int position, View? convertView, ViewGroup? parent)
        {
            var row = convertView as LinearLayout ?? CreateRow();
            var item = this[position];
            bool selected = item == host.currentItem;
            ((TextView)row.GetChildAt(0)!).Text = item.Name;
            ((TextView)row.GetChildAt(1)!).Text = item.Archived is not null ? $"ZIP · {item.Document}" :
                item.Name.EndsWith(".svideo", StringComparison.OrdinalIgnoreCase) ? "加密视频" : "本地视频";
            row.SetBackgroundColor(selected ? Tint : Panel);
            return row;
        }

        private LinearLayout CreateRow()
        {
            var row = host.Column();
            row.SetPadding(host.Dp(15), host.Dp(10), host.Dp(15), host.Dp(10));
            var name = host.Label("", 15, Ink, true);
            name.SetMaxLines(2);
            name.Ellipsize = TextUtils.TruncateAt.End;
            row.AddView(name);
            var subtitle = host.Label("", 12, Muted);
            subtitle.SetSingleLine();
            subtitle.Ellipsize = TextUtils.TruncateAt.Middle;
            row.AddView(subtitle);
            return row;
        }
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        LayoutForOrientation();
    }

    private void LayoutForOrientation()
    {
        SetTitleExpanded(false);
        header.Visibility = controls.Visibility = fullscreen ? ViewStates.Gone : ViewStates.Visible;
        stage.SetBackgroundColor(fullscreen ? Color.Black : Stage);
        ShowOverlay(fullscreen);
        if (libraryOverlay.Visibility == ViewStates.Visible)
            canvas.Post(() => { if (libraryOverlay.Visibility == ViewStates.Visible) SetLibraryVisible(true); });
        root.RequestApplyInsets();
    }

    private void SetFullscreen(bool enabled)
    {
        if (fullscreen == enabled) return;
        fullscreen = enabled;
        SetLocked(false);
        ((ViewGroup)progress.Parent!).RemoveView(progress);
        var host = enabled ? fullBottom : controls;
        host.AddView(progress, host.ChildCount - 1, new LinearLayout.LayoutParams(-1, Dp(enabled ? 36 : 32)));
        progress.ProgressTintList = ColorStateList.ValueOf(enabled ? SeekAccent : Ink);
        progress.ProgressBackgroundTintList = ColorStateList.ValueOf(enabled ? Color.Argb(85, 255, 255, 255) : Color.Rgb(88, 82, 79));
        progress.ThumbTintList = ColorStateList.ValueOf(Ink);
        SetLibraryVisible(false);
        ApplySystemBars();
        RequestedOrientation = enabled ? ScreenOrientation.SensorLandscape : ScreenOrientation.Unspecified;
        LayoutForOrientation();
    }

    private void ApplySystemBars()
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var bars = Window!.InsetsController;
            if (fullscreen)
            {
                if (bars is not null) bars.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
                bars?.Hide(WindowInsets.Type.SystemBars());
            }
            else
            {
                bars?.Show(WindowInsets.Type.SystemBars());
                const int light = (int)(WindowInsetsControllerAppearance.LightStatusBars |
                    WindowInsetsControllerAppearance.LightNavigationBars);
                bars?.SetSystemBarsAppearance(0, light);
            }
        }
        else ApplyLegacyBars();
    }

    private void ApplyLegacyBars()
    {
#pragma warning disable CS0618
        Window!.DecorView.SystemUiVisibility = (StatusBarVisibility)(fullscreen
            ? SystemUiFlags.Fullscreen | SystemUiFlags.HideNavigation | SystemUiFlags.ImmersiveSticky
            : SystemUiFlags.Visible);
#pragma warning restore CS0618
    }

    private sealed class SafeArea(MainActivity host) : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View? view, WindowInsets? insets)
        {
            if (insets is null) return null!;
            int left = 0, top = 0, right = 0, bottom = 0;
            // Android 15 lays this activity out edge to edge.
            if (OperatingSystem.IsAndroidVersionAtLeast(35))
            {
                var safe = insets.GetInsets(host.fullscreen ? WindowInsets.Type.DisplayCutout() :
                    WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                (left, top, right, bottom) = (safe.Left, safe.Top, safe.Right, safe.Bottom);
            }
            view?.SetPadding(left, top, right, bottom);
            return insets;
        }
    }

    private void ToggleZoom()
    {
        fill = !fill;
        zoomButton.Text = fill ? "适应" : "填满";
        zoomButton.ContentDescription = fill ? "恢复完整画面" : "放大填满播放区";
        ResizeVideoSurface();
    }

    private void SetVideoSize(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        videoWidth = width;
        videoHeight = height;
        ResizeVideoSurface();
    }

    private void ResizeVideoSurface()
    {
        if (stage.Width < 1 || stage.Height < 1) return;
        int width = stage.Width, height = stage.Height;
        if (videoWidth > 0 && videoHeight > 0)
        {
            (width, height) = VideoResolution.Fit(videoWidth, videoHeight, stage.Width, stage.Height);
            if (fill)
            {
                double scale = Math.Max((double)stage.Width / videoWidth, (double)stage.Height / videoHeight);
                double expandedWidth = videoWidth * scale, expandedHeight = videoHeight * scale;
                if (expandedWidth <= stage.Width * 4d && expandedHeight <= stage.Height * 4d)
                    (width, height) = ((int)Math.Round(expandedWidth), (int)Math.Round(expandedHeight));
            }
        }
        if (screen.LayoutParameters is not FrameLayout.LayoutParams layout || layout.Width != width || layout.Height != height)
            screen.LayoutParameters = new FrameLayout.LayoutParams(width, height, GravityFlags.Center);
    }

    private void UpdateTime(int position, int duration)
    {
        static string Format(int ms)
        {
            var value = TimeSpan.FromMilliseconds(Math.Max(0, ms));
            return value.TotalHours >= 1 ? value.ToString(@"h\:mm\:ss") : value.ToString(@"mm\:ss");
        }
        time.Text = $"{Format(position)} / {Format(duration)}";
        fullTime.Text = time.Text;
    }

    private void ResetControls()
    {
        SetTitleExpanded(false);
        progress.Enabled = false;
        progress.Progress = 0;
        UpdateTime(0, 0);
        playPause.Enabled = stopButton.Enabled = zoomButton.Enabled = speedButton.Enabled = false;
        SetPlayState("播放");
        emptyStage.Visibility = ViewStates.Visible;
        emptyStage.Text = "选择视频开始播放";
        detail.Visibility = ViewStates.Gone;
        SetLocked(false);
        fullQuality.Text = "";
        fullQuality.Enabled = fullSpeed.Enabled = false;
        ShowOverlay(fullscreen);
    }
}
