using Android.App;
using Android.Media;

namespace SecureVideo.Mobile;

public sealed partial class MainActivity
{
    private string decoderInfo = "";
    private int infoVersion;

    private void RefreshAcceleration(MediaPlayer media)
    {
        int request = ++infoVersion;
        int width = videoWidth, height = videoHeight;
        fullQuality.Text = $"{Math.Min(width, height)}P";
        string? codec = null, mime = null;
        try
        {
            using var metrics = media.Metrics;
            codec = metrics?.GetString(MediaPlayer.MetricsConstants.CodecVideo);
            mime = metrics?.GetString(MediaPlayer.MetricsConstants.MimeTypeVideo);
            if (string.IsNullOrEmpty(mime))
                mime = media.GetTrackInfo()?.Select(t => t.Format?.GetString(MediaFormat.KeyMime))
                    .FirstOrDefault(t => t?.StartsWith("video/") == true);
        }
        catch (Exception ex) { Android.Util.Log.Warn("SecureVideo", ex.Message); }
        string render = screen.IsHardwareAccelerated ? "界面硬件加速" : "界面软件渲染";
        decoderInfo = render + " · 正在检测解码器";
        detail.Text = $"{VideoResolution.Describe(width, height)} · {decoderInfo}";
        _ = DetectDecoder();

        async Task DetectDecoder()
        {
            var mode = await Task.Run(() => DecoderMode(codec, mime, width, height));
            if (request != infoVersion || media != player || lifetime.IsCancellationRequested) return;
            detail.Text = $"{VideoResolution.Describe(width, height)} · {render} · {mode}";
            decoderInfo = $"{render}\n{mode}" + (string.IsNullOrWhiteSpace(codec) ? "" : $"\n{codec}");
        }
    }

    private static string DecoderMode(string? name, string? mime, int width, int height)
    {
        const string unknown = "解码方式未知";
        if (!OperatingSystem.IsAndroidVersionAtLeast(29)) return unknown;
        try
        {
            using var list = new MediaCodecList(MediaCodecListKind.AllCodecs);
            var codecs = list.GetCodecInfos() ?? [];
            try
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    foreach (var active in codecs)
                    {
                        if (active.IsEncoder || (active.Name != name && active.CanonicalName != name)) continue;
                        if (active.IsHardwareAccelerated) return "硬件解码";
                        if (active.IsSoftwareOnly) return "软件解码";
                    }
                }
                if (string.IsNullOrEmpty(mime)) return unknown;
                using var format = MediaFormat.CreateVideoFormat(mime, width, height);
                foreach (var codec in codecs)
                {
                    if (codec.IsEncoder || !codec.IsHardwareAccelerated || codec.GetSupportedTypes()?.Contains(mime) != true) continue;
                    using var caps = codec.GetCapabilitiesForType(mime);
                    if (caps?.IsFormatSupported(format) == true) return "支持硬解，当前未确认";
                }
                return unknown;
            }
            finally { foreach (var codec in codecs) codec.Dispose(); }
        }
        catch (Exception ex) { Android.Util.Log.Warn("SecureVideo", ex.Message); return unknown; }
    }

    private void ShowVideoInfo()
    {
        if (!prepared) return;
        new AlertDialog.Builder(this).SetTitle("播放信息")!
            .SetMessage($"{VideoResolution.Describe(videoWidth, videoHeight)}\n{decoderInfo}")!
            .SetPositiveButton(fill ? "适应屏幕" : "填满屏幕", (_, _) => ToggleZoom())!
            .SetNegativeButton("关闭", (_, _) => RestartOverlayTimer())!.Show();
    }
}
