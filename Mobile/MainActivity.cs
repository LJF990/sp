using System.Security.Cryptography;
using Stopwatch = System.Diagnostics.Stopwatch;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Media;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using Uri = Android.Net.Uri;
using OperationCanceledException = System.OperationCanceledException;
using Orientation = Android.Widget.Orientation;
using Path = System.IO.Path;
using Stream = System.IO.Stream;

namespace SecureVideo.Mobile;

[Activity(Label = "加密视频播放器", MainLauncher = true, Exported = true,
    Theme = "@android:style/Theme.Material.NoActionBar", ConfigurationChanges =
        Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize)]
public sealed class MainActivity : Activity
{
    private const int PickMedia = 10;
    private const int PickConfig = 11;
    private const int SaveDevice = 12;
    private readonly List<MediaItem> items = [];
    private readonly Handler dispatcher = new(Looper.MainLooper!);
    private readonly CancellationTokenSource lifetime = new();
    private TextView status = null!;
    private ListView list = null!;
    private SurfaceView screen = null!;
    private FrameLayout videoArea = null!;
    private int videoWidth, videoHeight;
    private SeekBar progress = null!;
    private Button playPause = null!;
    private MediaPlayer? player;
    private StreamMediaSource? source;
    private CancellationTokenSource? playing;
    private OfflineLicenseStore? licenses;
    private AlertDialog? passwordDialog;
    private bool prepared;
    private bool seeking;
    private bool surfaceReady;
    private sealed record MediaItem(Uri Uri, string Document, ZipVideoEntry? Archived)
    {
        public string Name => Archived is null ? Document : Archived.Name;
        public override string ToString() => Archived is null ? Document : $"{Archived.Name}\n{Document}";
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.Secure);
        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetPadding(Dp(14), Dp(10), Dp(14), Dp(8));
        root.SetBackgroundColor(Color.Rgb(14, 17, 25));
        SetContentView(root);

        var title = new TextView(this) { Text = "加密视频播放器", TextSize = 21 };
        title.SetTextColor(Color.Rgb(241, 243, 255));
        root.AddView(title);
        var actions = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        root.AddView(actions);
        AddButton(actions, "添加视频 / ZIP", () => Browse(PickMedia));
        AddButton(actions, "导入离线授权", () => Browse(PickConfig));
        AddButton(actions, "导出设备申请", ExportDevice);
        screen = new SurfaceView(this);
        screen.Holder!.AddCallback(new DisplaySurface(this));
        videoArea = new FrameLayout(this);
        videoArea.AddView(screen, new FrameLayout.LayoutParams(1, 1, GravityFlags.Center));
        videoArea.LayoutChange += (_, _) => ResizeVideoSurface();
        root.AddView(videoArea, new LinearLayout.LayoutParams(-1, 0, 3));
        progress = new SeekBar(this) { Enabled = false };
        progress.StartTrackingTouch += (_, _) => seeking = true;
        progress.StopTrackingTouch += (_, _) =>
        {
            seeking = false;
            if (prepared) player?.SeekTo(progress.Progress);
        };
        root.AddView(progress);
        var controls = new LinearLayout(this) { Orientation = Orientation.Horizontal };
        root.AddView(controls);
        playPause = AddButton(controls, "暂停", TogglePlayback);
        playPause.Enabled = false;
        AddButton(controls, "停止", StopPlayback);
        AddButton(controls, "修改密码", ChangePlaybackPassword);
        status = new TextView(this) { Text = "选择本地视频或 ZIP 压缩包" };
        status.SetTextColor(Color.Rgb(175, 179, 255));
        root.AddView(status);
        list = new ListView(this);
        list.ItemClick += async (_, e) =>
        {
            if (e.Position >= 0 && e.Position < items.Count) await Play(items[e.Position]);
        };
        root.AddView(list, new LinearLayout.LayoutParams(-1, 0, 2));

        try
        {
            using var embedded = typeof(MainActivity).Assembly.GetManifestResourceStream("SecureVideo.OfflineIssuer");
            using var reader = embedded is null ? null : new StreamReader(embedded);
            licenses = new OfflineLicenseStore(Path.Combine(FilesDir!.AbsolutePath, "offline-licenses"),
                reader?.ReadToEnd() ?? "", OpenOfflineDevice);
        }
        catch (Exception error) { status.Text = error.Message; }
        UpdateProgress();
    }

    private int Dp(int value) => (int)(value * Resources!.DisplayMetrics!.Density + .5f);

    private Button AddButton(LinearLayout row, string label, Action click)
    {
        var button = new Button(this) { Text = label, TextSize = 12 };
        button.SetAllCaps(false);
        button.Click += (_, _) => click();
        row.AddView(button, new LinearLayout.LayoutParams(0, -2, 1));
        return button;
    }

    private void Browse(int request)
    {
        using var picker = new Intent(Intent.ActionOpenDocument);
        picker.AddCategory(Intent.CategoryOpenable);
        picker.SetType("*/*");
        StartActivityForResult(picker, request);
    }

    private RSA OpenOfflineDevice() => MobileAuthorization.OpenDevice(FilesDir!.AbsolutePath, "offline-v1");

    private EditText AddPasswordField(LinearLayout panel, string hint)
    {
        var field = new EditText(this)
        {
            Hint = hint,
            InputType = InputTypes.ClassText | InputTypes.TextVariationPassword
        };
        field.SetSingleLine(true);
        field.SetFilters([new InputFilterLengthFilter(Protocol.MaximumPasswordLength)]);
        panel.AddView(field);
        return field;
    }

    private LinearLayout PasswordForm()
    {
        var panel = new LinearLayout(this) { Orientation = Orientation.Vertical };
        panel.SetPadding(Dp(24), 0, Dp(24), 0);
        return panel;
    }

    private void ChangePlaybackPassword()
    {
        if (licenses is not { } store || passwordDialog is not null) return;
        StopPlayback();
        var settings = store.PlaybackPassword;
        var panel = PasswordForm();
        panel.AddView(new TextView(this) { Text = "密码仅在本设备生效。设置后，播放已授权的加密视频时需输入密码。" });
        var current = settings.IsConfigured ? AddPasswordField(panel, "旧密码") : null;
        var next = AddPasswordField(panel, "新密码（至少 3 位）");
        var confirm = AddPasswordField(panel, "确认新密码");
        var error = new TextView(this);
        error.SetTextColor(Color.Rgb(255, 150, 150));
        panel.AddView(error);
        var dialog = new AlertDialog.Builder(this).SetTitle("修改本机播放密码")!.SetView(panel)!
            .SetNegativeButton("取消", (_, _) => { })!.SetPositiveButton("保存", (_, _) => { })!.Create()!;
        passwordDialog = dialog;
        dialog.DismissEvent += (_, _) =>
        {
            if (ReferenceEquals(passwordDialog, dialog)) passwordDialog = null;
            if (current is not null) current.Text = "";
            next.Text = confirm.Text = "";
        };
        dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        dialog.Show();
        var save = dialog.GetButton((int)DialogButtonType.Positive)!;
        save.Click += async (_, _) =>
        {
            save.Enabled = false;
            string? old = current?.Text;
            string replacement = next.Text ?? "", confirmation = confirm.Text ?? "";
            try
            {
                await Task.Run(() => settings.Change(old, replacement, confirmation));
                if (!lifetime.IsCancellationRequested) status.Text = "本机播放密码已保存。";
                if (dialog.IsShowing) dialog.Dismiss();
            }
            catch (Exception failure)
            {
                if (dialog.IsShowing) error.Text = failure.Message;
            }
            finally { if (dialog.IsShowing) save.Enabled = true; }
        };
    }

    private Task<string?> AskPlaybackPassword()
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = PasswordForm();
        var field = AddPasswordField(panel, "本机播放密码");
        var dialog = new AlertDialog.Builder(this).SetTitle("解锁加密视频")!.SetView(panel)!
            .SetNegativeButton("取消", (_, _) => { })!
            .SetPositiveButton("解锁", (_, _) => result.TrySetResult(field.Text ?? ""))!.Create()!;
        passwordDialog = dialog;
        dialog.DismissEvent += (_, _) =>
        {
            field.Text = "";
            if (ReferenceEquals(passwordDialog, dialog)) passwordDialog = null;
            result.TrySetResult(null);
        };
        dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        dialog.Show();
        return result.Task;
    }

    private async Task<(byte[] Key, DateTimeOffset Expires, string Author)> OpenMemberVideo(
        OfflineLicenseStore store, Guid video, CancellationToken token)
    {
        try { return await Task.Run(() => store.Open(video), token); }
        catch (PlaybackPasswordRequiredException)
        {
            token.ThrowIfCancellationRequested();
            string password = await AskPlaybackPassword() ?? throw new OperationCanceledException("已取消解锁。");
            token.ThrowIfCancellationRequested();
            return await Task.Run(() => store.Open(video, password), token);
        }
    }

    private void ExportDevice()
    {
        using var picker = new Intent(Intent.ActionCreateDocument);
        picker.AddCategory(Intent.CategoryOpenable);
        picker.SetType("application/octet-stream");
        picker.PutExtra(Intent.ExtraTitle, "设备申请.svrequest");
        StartActivityForResult(picker, SaveDevice);
    }

    protected override async void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data?.Data is not { } uri || lifetime.IsCancellationRequested) return;
        try
        {
            if (requestCode == SaveDevice)
            {
                using var device = OpenOfflineDevice();
                using var output = ContentResolver!.OpenOutputStream(uri, "wt") ?? throw new IOException("无法保存设备申请。");
                output.Write(device.ExportSubjectPublicKeyInfo());
                status.Text = "已保存设备申请文件，请发给管理员。";
                return;
            }
            if (requestCode == PickConfig)
            {
                using var input = ContentResolver!.OpenInputStream(uri) ?? throw new IOException("无法读取授权文件。");
                if (licenses is null) throw new InvalidOperationException("离线授权不可用。");
                var permission = licenses.Import(input);
                status.Text = $"已导入 {permission.Videos.Count} 部视频的授权，有效至 {permission.Expires.ToLocalTime():yyyy-MM-dd HH:mm}。";
                return;
            }

            if (requestCode != PickMedia) return;
            string name = DisplayName(uri);
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                status.Text = "正在读取 ZIP 目录…";
                var videos = await Task.Run(() =>
                {
                    using var input = new DocumentFile(ContentResolver!, uri);
                    if (VideoHeader.ReadIfEncrypted(input.Stream) is not null) return null;
                    return ZipVideo.List(input.Stream, lifetime.Token);
                }, lifetime.Token);
                if (lifetime.IsCancellationRequested) return;
                if (videos is not null)
                {
                    AddItems(videos.Select(entry => new MediaItem(uri, name, entry)));
                    status.Text = videos.Count == 0 ? "ZIP 中没有支持的视频。" : $"已列出 {videos.Count} 个条目。点击条目播放。";
                    return;
                }
            }
            var item = new MediaItem(uri, name, null);
            AddItems([item]);
            await Play(item);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!lifetime.IsCancellationRequested) status.Text = error.Message; }
    }

    private string DisplayName(Uri uri)
    {
        using var cursor = ContentResolver!.Query(uri, ["_display_name"], null, null, null);
        return cursor is not null && cursor.MoveToFirst() ? cursor.GetString(0) ?? "视频" : uri.LastPathSegment ?? "视频";
    }

    private void AddItems(IEnumerable<MediaItem> results)
    {
        foreach (var item in results)
            if (!items.Any(old => old.Uri.Equals(item.Uri) && old.Archived?.Index == item.Archived?.Index))
                items.Add(item);
        items.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        list.Adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleListItem1,
            items.Select(item => item.ToString()).ToArray());
    }

    private async Task Play(MediaItem item)
    {
        if (passwordDialog is not null) return;
        StopPlayback();
        if (!surfaceReady) { status.Text = "视频画面尚未就绪，请再点一次。"; return; }
        var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        playing = request;
        var token = request.Token;
        DocumentFile? file = null;
        Stream? archive = null;
        Stream? decrypted = null;
        try
        {
            status.Text = "正在打开 " + item.Name;
            file = new DocumentFile(ContentResolver!, item.Uri);
            archive = item.Archived is { } archived ? ZipVideo.Open(file.Stream, archived, token) : null;
            var input = archive ?? file.Stream;
            DateTimeOffset? expiry = null;
            string? author = null;
            var header = await Task.Run(() => VideoHeader.ReadIfEncrypted(input), token);
            if (header is not null)
            {
                if (licenses is not { } store) throw new InvalidOperationException("离线授权不可用。");
                var (key, expires, encryptedBy) = await OpenMemberVideo(store, header.MediaId, token);
                expiry = expires;
                author = encryptedBy;
                try
                {
                    token.ThrowIfCancellationRequested();
                    decrypted = new EncryptedVideoReader(input, key, header.MediaId);
                }
                finally { CryptographicOperations.ZeroMemory(key); }
                input = decrypted;
            }
            token.ThrowIfCancellationRequested();

            var media = new MediaPlayer();
            player = media;
            source = new StreamMediaSource(input, file);
            file = null;
            archive = decrypted = null;
            media.SetDataSource(source);
            media.SetDisplay(screen.Holder);
            media.VideoSizeChanged += (_, e) =>
            {
                if (player == media) SetVideoSize(e.Width, e.Height);
            };
            media.Prepared += (_, _) =>
            {
                if (player != media) return;
                SetVideoSize(media.VideoWidth, media.VideoHeight);
                prepared = true;
                progress.Enabled = media.Duration > 0;
                progress.Max = Math.Max(media.Duration, 1);
                playPause.Enabled = true;
                playPause.Text = "暂停";
                media.Start();
                string details = author is null ? item.Name : $"{item.Name} · 加密者：{author}";
                status.Text = videoWidth > 0 ? $"{details} · {VideoResolution.Describe(videoWidth, videoHeight)}" : details;
            };
            media.Completion += (_, _) =>
            {
                if (player != media) return;
                StopPlayback();
                status.Text = "播放结束";
            };
            media.Error += (_, e) =>
            {
                e.Handled = true;
                if (player != media) return;
                StopPlayback();
                status.Text = "此视频无法播放。请检查文件、压缩方式和设备支持的编码。";
            };
            media.PrepareAsync();
            if (expiry is { } expiresAt) _ = MonitorExpiry(expiresAt, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (playing == request)
            {
                StopPlayback();
                status.Text = error.Message;
            }
        }
        finally
        {
            decrypted?.Dispose();
            archive?.Dispose();
            file?.Dispose();
        }
    }

    private void SetVideoSize(int width, int height)
    {
        if (width < 1 || height < 1 || (width == videoWidth && height == videoHeight)) return;
        videoWidth = width;
        videoHeight = height;
        ResizeVideoSurface();
    }

    private void ResizeVideoSurface()
    {
        if (videoArea.Width < 1 || videoArea.Height < 1) return;
        int maxWidth = videoArea.Width;
        int maxHeight = videoArea.Height;
        var (width, height) = videoWidth > 0 && videoHeight > 0
            ? VideoResolution.Fit(videoWidth, videoHeight, maxWidth, maxHeight)
            : (maxWidth, maxHeight);
        if (screen.LayoutParameters is not FrameLayout.LayoutParams layout ||
            layout.Width != width || layout.Height != height)
        {
            screen.LayoutParameters = new FrameLayout.LayoutParams(width, height, GravityFlags.Center);
        }
    }

    private async Task MonitorExpiry(DateTimeOffset expires, CancellationToken token)
    {
        var started = DateTimeOffset.UtcNow;
        var elapsed = Stopwatch.StartNew();
        try
        {
            while (DateTimeOffset.UtcNow < expires && elapsed.Elapsed < expires - started)
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            if (token.IsCancellationRequested) return;
            StopPlayback();
            status.Text = "离线授权已到期，请导入新的授权文件。";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void UpdateProgress()
    {
        if (lifetime.IsCancellationRequested) return;
        if (prepared && !seeking && player is { } media) progress.Progress = media.CurrentPosition;
        dispatcher.PostDelayed(UpdateProgress, 400);
    }

    private void TogglePlayback()
    {
        if (!prepared || player is not { } media) return;
        if (media.IsPlaying) { media.Pause(); playPause.Text = "继续"; }
        else { media.Start(); playPause.Text = "暂停"; }
    }

    private void StopPlayback()
    {
        var request = playing;
        playing = null;
        request?.Cancel();
        request?.Dispose();
        prepared = false;
        videoWidth = videoHeight = 0;
        seeking = false;
        var media = player;
        player = null;
        if (media is not null) { media.Release(); media.Dispose(); }
        if (source is not null) { source.Close(); source.Dispose(); source = null; }
        progress.Enabled = false;
        progress.Progress = 0;
        playPause.Enabled = false;
        playPause.Text = "暂停";
    }

    protected override void OnStop()
    {
        StopPlayback();
        passwordDialog?.Dismiss();
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        lifetime.Cancel();
        dispatcher.RemoveCallbacksAndMessages(null);
        StopPlayback();
        base.OnDestroy();
    }

    private sealed class DisplaySurface(MainActivity activity) : Java.Lang.Object, ISurfaceHolderCallback
    {
        public void SurfaceCreated(ISurfaceHolder holder) => activity.surfaceReady = true;
        public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height) { }
        public void SurfaceDestroyed(ISurfaceHolder holder)
        {
            activity.surfaceReady = false;
            activity.StopPlayback();
        }
    }
}
