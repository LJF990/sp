using System.Diagnostics;
using System.Security.Cryptography;
using Android.Media;
using Android.Views;
using Stream = System.IO.Stream;

namespace SecureVideo.Mobile;

public sealed partial class MainActivity
{
    private MediaItem? currentItem;
    private MediaPlayer? player;
    private StreamMediaSource? source;
    private CancellationTokenSource? playing;
    private ISurfaceHolder? display;
    private bool prepared, foreground, resumeOnStart;

    private async Task Play(MediaItem item)
    {
        if (passwordDialog is not null || lifetime.IsCancellationRequested) return;
        StopPlayback();
        currentItem = item;
        UpdateVideoList();
        title.Text = item.Name;
        SetTitleExpanded(false);
        emptyStage.Text = "正在加载视频…";
        stopButton.Enabled = true;
        SetStatus("正在打开视频…");

        var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        playing = request;
        var token = request.Token;
        DocumentFile? file = null;
        Stream? archive = null, decrypted = null;
        try
        {
            var resolver = ContentResolver!;
            DateTimeOffset? expires = null;
            bool direct = item.Archived is null && !item.Name.EndsWith(".svideo", StringComparison.OrdinalIgnoreCase);
            if (!direct)
            {
                file = await Task.Run(() => new DocumentFile(resolver, item.Uri), token);
                if (item.Archived is { } entry)
                    archive = await Task.Run(() => ZipVideo.Open(file.Stream, entry, token), token);
                Stream input = archive ?? file.Stream;
                var header = await Task.Run(() => VideoHeader.ReadIfEncrypted(input), token);
                if (item.Name.EndsWith(".svideo", StringComparison.OrdinalIgnoreCase) && header is null)
                    throw new InvalidDataException("此文件没有有效的加密视频头。");

                if (header is not null)
                {
                    var store = licenses ?? throw new InvalidOperationException("离线授权不可用。");
                    var access = await OpenMemberVideo(store, header.MediaId, token);
                    try
                    {
                        token.ThrowIfCancellationRequested();
                        decrypted = await Task.Run(() => new EncryptedVideoReader(input, access.Key, header.MediaId,
                            static key => new AndroidVideoDecryptor(key)), token);
                    }
                    finally { CryptographicOperations.ZeroMemory(access.Key); }
                    expires = access.Expires;
                }
            }

            token.ThrowIfCancellationRequested();
            var media = new MediaPlayer();
            player = media;
            if (direct)
            {
                media.SetDataSource(this, item.Uri);
            }
            else
            {
                source = new StreamMediaSource(decrypted ?? archive ?? file!.Stream, file!, token);
                file = null;
                archive = decrypted = null;
                media.SetDataSource(source);
            }
            if (display is not null) media.SetDisplay(display);

            media.VideoSizeChanged += (_, e) => RunOnUiThread(() =>
                RunPlayerAction(media, _ => SetVideoSize(e.Width, e.Height)));
            media.Prepared += (_, _) => RunOnUiThread(() =>
                RunPlayerAction(media, p =>
                {
                    SetVideoSize(p.VideoWidth, p.VideoHeight);
                    if (p.VideoWidth <= 0 || p.VideoHeight <= 0)
                        throw new InvalidDataException("文件没有可播放的视频轨道，或此设备不支持该编码。");
                    prepared = true;
                    fullQuality.Enabled = fullSpeed.Enabled = true;
                    progress.Max = Math.Max(1, p.Duration);
                    progress.Enabled = p.Duration > 0;
                    UpdateTime(0, p.Duration);
                    playPause.Enabled = stopButton.Enabled = zoomButton.Enabled = speedButton.Enabled = true;
                    emptyStage.Visibility = ViewStates.Gone;
                    RefreshAcceleration(p);
                    detail.Visibility = ViewStates.Visible;
                    resumeOnStart = true;
                    ResumeIfReady(p);
                    SetStatus(expires is null ? "本地播放" : "离线授权播放");
                }));
            media.Completion += (_, _) => RunOnUiThread(() => RunPlayerAction(media, p =>
            {
                resumeOnStart = false;
                SetPlayState("重播");
                progress.Progress = Math.Max(0, p.Duration);
                UpdateTime(p.Duration, p.Duration);
                SetStatus("播放结束");
            }));
            media.Info += (_, e) =>
            {
                if (e.What == MediaInfo.VideoRenderingStart)
                    RunOnUiThread(() => { if (prepared && player == media) RefreshAcceleration(media); });
            };
            media.Error += (_, e) =>
            {
                e.Handled = true;
                var code = $"{(int)e.What}/{e.Extra}";
                RunOnUiThread(() =>
                {
                    if (player == media)
                        ShowPlaybackError(source?.Failure ??
                            $"无法播放此视频（{code}）。请检查文件是否完整，或尝试 H.264 视频。");
                });
            };
            media.PrepareAsync();
            if (expires is { } expiry) _ = MonitorExpiry(expiry, token);
            _ = MonitorPreparation(media, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (playing == request) ShowPlaybackError(error.Message);
        }
        finally
        {
            DisposeMediaInput(decrypted ?? archive, file);
        }
    }

    private async Task MonitorPreparation(MediaPlayer media, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(45), token);
            if (player == media && !prepared)
                ShowPlaybackError("加载超时。请尝试将文件保存到手机本地后再播放。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task MonitorExpiry(DateTimeOffset expires, CancellationToken token)
    {
        var started = DateTimeOffset.UtcNow;
        var elapsed = Stopwatch.StartNew();
        try
        {
            while (DateTimeOffset.UtcNow < expires && elapsed.Elapsed < expires - started)
            {
                member?.CheckDate();
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            if (!token.IsCancellationRequested) ShowPlaybackError("离线权限已到期，请联系管理员续期。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { if (!token.IsCancellationRequested) ShowPlaybackError(error.Message); }
    }

    private void RunPlayerAction(MediaPlayer media, Action<MediaPlayer> action)
    {
        if (player != media || lifetime.IsCancellationRequested) return;
        try { action(media); }
        catch (Exception error) { ShowPlaybackError(error.Message); }
    }

    private void ShowPlaybackError(string message)
    {
        Android.Util.Log.Warn("SecureVideo", message);
        StopPlayback();
        emptyStage.Text = "播放失败";
        SetStatus(message);
    }

    private void UpdateProgress()
    {
        if (lifetime.IsCancellationRequested) return;
        if (foreground && prepared && !seeking && player is { } media)
            RunPlayerAction(media, p =>
            {
                HideIdleControls();
                int position = Math.Clamp(p.CurrentPosition, 0, progress.Max);
                progress.Progress = position;
                UpdateTime(position, progress.Max);
            });
        dispatcher.PostDelayed(UpdateProgress, 300);
    }

    private void SeekTo(int position)
    {
        if (prepared && player is { } media)
            RunPlayerAction(media, p => p.SeekTo(position, MediaPlayerSeekMode.Closest));
    }

    private void TogglePlayback()
    {
        if (!prepared || player is not { } media) return;
        RunPlayerAction(media, p =>
        {
            if (p.IsPlaying)
            {
                p.Pause();
                resumeOnStart = false;
                SetPlayState("继续");
            }
            else
            {
                resumeOnStart = true;
                ResumeIfReady(p);
            }
        });
    }

    private void ResumeIfReady(MediaPlayer media)
    {
        if (!resumeOnStart || !foreground || !prepared || display is null) return;
        media.Start();
        TrySetPlaybackSpeed(speed);
        SetPlayState("暂停");
    }

    private bool TrySetPlaybackSpeed(float value)
    {
        if (!prepared || player is not { } media) return false;
        try
        {
            // Setting playback params on a paused MediaPlayer can start it. Apply on resume instead.
            if (media.IsPlaying)
            {
                using var parameters = new PlaybackParams();
                parameters.AllowDefaults();
                parameters.SetSpeed(value);
                media.PlaybackParams = parameters;
            }
            return true;
        }
        catch (Exception error)
        {
            Android.Util.Log.Warn("SecureVideo", error.Message);
            SetStatus("此设备暂时无法使用所选倍速。");
            return false;
        }
    }

    private void StopPlayback()
    {
        var request = playing;
        playing = null;
        request?.Cancel();
        request?.Dispose();
        prepared = seeking = resumeOnStart = false;
        videoWidth = videoHeight = 0;
        var media = player;
        player = null;
        var previousSource = source;
        source = null;
        try { media?.Release(); }
        catch (Exception error) { Android.Util.Log.Warn("SecureVideo", error.Message); }
        finally
        {
            DisposeMediaInput(media, null);
            try { previousSource?.Close(); }
            catch (Exception error) { Android.Util.Log.Warn("SecureVideo", error.Message); }
            DisposeMediaInput(previousSource, null);
        }
        ResetControls();
    }

    private static void DisposeMediaInput(IDisposable? stream, IDisposable? owner)
    {
        try { stream?.Dispose(); }
        catch (Exception error) { Android.Util.Log.Warn("SecureVideo", error.Message); }
        finally
        {
            try { owner?.Dispose(); }
            catch (Exception error) { Android.Util.Log.Warn("SecureVideo", error.Message); }
        }
    }

    protected override void OnStart()
    {
        base.OnStart();
        foreground = true;
        if (player is { } media) RunPlayerAction(media, ResumeIfReady);
    }

    protected override void OnStop()
    {
        foreground = false;
        if (prepared && player is { } media)
            RunPlayerAction(media, p => { if (p.IsPlaying) p.Pause(); });
        if (!pickingAccountText) passwordDialog?.Dismiss();
        base.OnStop();
    }

#pragma warning disable CS0672, CS0618, CA1422
    public override void OnBackPressed()
    {
        if (libraryOverlay.Visibility == ViewStates.Visible) SetLibraryVisible(false);
        else if (fullscreen && locked) SetLocked(false);
        else if (titleExpanded) SetTitleExpanded(false);
        else if (fullscreen) SetFullscreen(false);
        else if (playing is not null)
        {
            StopPlayback();
            currentItem = null;
            title.Text = "未选择视频";
            SetTitleExpanded(false);
            SetStatus("已停止播放");
            UpdateVideoList();
            SetLibraryVisible(true);
        }
        else base.OnBackPressed();
    }
#pragma warning restore CS0672, CS0618, CA1422

    protected override void OnDestroy()
    {
        lifetime.Cancel();
        passwordDialog?.Dismiss();
        dispatcher.RemoveCallbacksAndMessages(null);
        StopPlayback();
        member?.Dispose();
        base.OnDestroy();
    }

    private sealed class DisplaySurface(MainActivity host) : Java.Lang.Object, ISurfaceHolderCallback
    {
        public void SurfaceCreated(ISurfaceHolder holder)
        {
            host.display = holder;
            if (host.player is { } media) host.RunPlayerAction(media, p =>
            {
                p.SetDisplay(holder);
                host.ResumeIfReady(p);
            });
        }

        public void SurfaceChanged(ISurfaceHolder holder, Android.Graphics.Format format, int width, int height) { }

        public void SurfaceDestroyed(ISurfaceHolder holder)
        {
            host.display = null;
            if (host.player is { } media) host.RunPlayerAction(media, p =>
            {
                if (host.prepared && p.IsPlaying) p.Pause();
                p.SetDisplay(null);
            });
        }
    }
}
