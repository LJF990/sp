using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using Resource = global::Mobile.Resource;

namespace SecureVideo.Mobile;

public sealed partial class MainActivity
{
    private static readonly Color SeekAccent = Color.Rgb(255, 104, 151);
    private FrameLayout overlay = null!;
    private LinearLayout fullTop = null!, fullBottom = null!;
    private ImageButton lockButton = null!, nextButton = null!, fullPlay = null!;
    private TextView fullTitle = null!, fullTime = null!, fullSpeed = null!, fullQuality = null!;
    private bool locked;
    private long hideAt;

    private void BuildFullscreenControls()
    {
        overlay = new FrameLayout(this) { Visibility = ViewStates.Gone };
        canvas.AddView(overlay, new FrameLayout.LayoutParams(-1, -1));
        RippleDrawable Ripple() => new(ColorStateList.ValueOf(Color.Argb(65, 255, 255, 255)), null,
            Shape(Color.White, 24));
        ImageButton Icon(int drawable, string description, Action action)
        {
            var button = new ImageButton(this) { Background = Ripple(), ContentDescription = description };
            button.SetImageResource(drawable);
            button.Click += (_, _) => { RestartOverlayTimer(); action(); };
            return button;
        }
        TextView Command(string caption, Action action)
        {
            var text = Label(caption, 16, Color.White);
            text.SetSingleLine();
            text.SetMinWidth(Dp(66));
            text.SetPadding(Dp(10), 0, Dp(10), 0);
            text.Gravity = GravityFlags.Center;
            text.Background = Ripple();
            text.Click += (_, _) => { RestartOverlayTimer(); action(); };
            return text;
        }
        int[] shade = [Color.Argb(190, 0, 0, 0), Color.Argb(112, 0, 0, 0), Color.Transparent];
        fullTop = Row();
        fullTop.Background = new GradientDrawable(GradientDrawable.Orientation.TopBottom, shade);
        fullTop.SetPadding(Dp(14), Dp(6), Dp(24), Dp(26));
        fullTop.AddView(Icon(Resource.Drawable.player_back, "退出全屏", () => SetFullscreen(false)),
            new LinearLayout.LayoutParams(Dp(48), Dp(48)));
        fullTitle = Label("视频播放器", 18, Color.White);
        fullTitle.SetSingleLine();
        fullTitle.Ellipsize = TextUtils.TruncateAt.End;
        fullTitle.Gravity = GravityFlags.CenterVertical;
        fullTitle.SetShadowLayer(3, 0, 1, Color.Black);
        fullTop.AddView(fullTitle, new LinearLayout.LayoutParams(0, Dp(48), 1));
        overlay.AddView(fullTop, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Top));

        lockButton = Icon(Resource.Drawable.player_unlocked, "锁定播放控件", () => SetLocked(!locked));
        overlay.AddView(lockButton, new FrameLayout.LayoutParams(Dp(48), Dp(48),
            GravityFlags.Right | GravityFlags.CenterVertical) { RightMargin = Dp(14) });

        fullBottom = Column();
        fullBottom.SetPadding(Dp(16), Dp(25), Dp(16), Dp(6));
        fullBottom.Background = new GradientDrawable(GradientDrawable.Orientation.BottomTop, shade);
        fullTime = Label("", 14, Color.White);
        fullTime.SetShadowLayer(3, 0, 1, Color.Black);
        fullBottom.AddView(fullTime, new LinearLayout.LayoutParams(-2, -2) { LeftMargin = Dp(15) });
        // The same SeekBar moves here on entering fullscreen, keeping the drag state and duration.
        var actions = Row();
        actions.SetGravity(GravityFlags.CenterVertical);
        fullPlay = Icon(Resource.Drawable.player_play, "播放", TogglePlayback);
        nextButton = Icon(Resource.Drawable.player_next, "下一集", PlayNext);
        actions.AddView(fullPlay, new LinearLayout.LayoutParams(Dp(48), Dp(48)));
        actions.AddView(nextButton, new LinearLayout.LayoutParams(Dp(48), Dp(48)) { LeftMargin = Dp(6) });
        actions.AddView(new Space(this), new LinearLayout.LayoutParams(0, 1, 1));
        actions.AddView(Command("选集", () => SetLibraryVisible(true)), new LinearLayout.LayoutParams(-2, Dp(48)));
        fullSpeed = Command("倍速", ShowSpeedMenu);
        fullSpeed.ContentDescription = "播放倍速";
        actions.AddView(fullSpeed, new LinearLayout.LayoutParams(-2, Dp(48)));
        fullQuality = Command("", ShowVideoInfo);
        fullQuality.ContentDescription = "分辨率与加速状态";
        actions.AddView(fullQuality, new LinearLayout.LayoutParams(-2, Dp(48)));
        fullBottom.AddView(actions);
        overlay.AddView(fullBottom, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Bottom));
    }

    private async void PlayNext()
    {
        int index = currentItem == null ? -1 : items.IndexOf(currentItem);
        if (index >= 0 && index + 1 < items.Count) await Play(items[index + 1]);
    }

    private void SetLocked(bool enabled)
    {
        locked = enabled;
        lockButton.SetImageResource(locked ? Resource.Drawable.player_locked : Resource.Drawable.player_unlocked);
        lockButton.ContentDescription = locked ? "解锁播放控件" : "锁定播放控件";
        fullTop.Visibility = fullBottom.Visibility = locked ? ViewStates.Gone : ViewStates.Visible;
        ShowOverlay(fullscreen);
    }

    private void SetPlayState(string label)
    {
        playPause.Text = fullPlay.ContentDescription = label;
        fullPlay.SetImageResource(label == "暂停" ? Resource.Drawable.player_pause : Resource.Drawable.player_play);
        fullPlay.Enabled = lockButton.Enabled = prepared;
        ShowOverlay(fullscreen);
    }

    private void ShowOverlay(bool visible)
    {
        overlay.Visibility = fullscreen && visible ? ViewStates.Visible : ViewStates.Gone;
        RestartOverlayTimer();
    }

    private void RestartOverlayTimer() => hideAt = SystemClock.UptimeMillis() + 3000;

    private void HideIdleControls()
    {
        if (fullscreen && overlay.Visibility == ViewStates.Visible && (resumeOnStart || locked) &&
            libraryOverlay.Visibility != ViewStates.Visible && SystemClock.UptimeMillis() >= hideAt)
            ShowOverlay(false);
    }
}
