using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Int32Rect = System.Windows.Int32Rect;

namespace SecureVideo.Player;

internal sealed record RecordingAreas(Int32Rect Monitor, Int32Rect Video, Int32Rect Title, Int32Rect Progress, Int32Rect Speed)
{
    public string? TitlePreview { get; init; }
    public string? ProgressPreview { get; init; }
    public string? SpeedPreview { get; init; }

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SecureVideo", "recording-areas.json");

    public static RecordingAreas Load(Int32Rect monitor)
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<RecordingAreas>(File.ReadAllBytes(FilePath)) is { } saved
                && saved.Monitor == monitor) return saved;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { }
        return new(monitor, default, default, default, default);
    }

    public bool Valid(Int32Rect area) => area.Width >= 8 && area.Height >= 8 &&
        area.X >= Monitor.X && area.Y >= Monitor.Y && (long)area.X + area.Width <= Monitor.X + Monitor.Width &&
        (long)area.Y + area.Height <= Monitor.Y + Monitor.Height;

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        OfflineLicenseStore.WriteFile(FilePath, JsonSerializer.SerializeToUtf8Bytes(this));
    }
}

internal sealed record RecordingPlan(string Title, TimeSpan? Duration, double Speed = 1, int Position = 0, int Total = 0)
{
    private static string Normalize(string text) => Regex.Replace(text.Normalize(NormalizationForm.FormKC), @"\s+", "");

    internal static RecordingPlan Parse(string title, string progress, string speed)
    {
        var cleaned = ParseTitle(title);
        if (progress.Length == 0 && speed.Length == 0) return new(cleaned, null);

        double factor = ParseSpeed(speed);
        var (position, total) = ParseProgress(progress);
        var duration = TimeSpan.FromSeconds((total - (position ?? 0)) / factor);
        if (duration < TimeSpan.FromSeconds(1) || duration > TimeSpan.FromHours(24))
            throw new InvalidDataException("剩余录制时间不足 1 秒或超过 24 小时，请核对进度和倍速。");
        return new(cleaned, duration, factor, position ?? 0, total);
    }

    internal static string ParseTitle(string title)
    {
        // Compatibility normalization would turn full-width punctuation into invalid file characters.
        var cleaned = Regex.Replace(title.Normalize(), @"\s+", " ").Trim();
        if (!cleaned.Any(char.IsLetterOrDigit)) throw new InvalidDataException("未识别到视频名称，请重新框选标题。");
        return cleaned;
    }

    internal static double ParseSpeed(string speed)
    {
        var rate = Normalize(speed).Replace(',', '.').Replace('。', '.').Replace('·', '.').Replace('O', '0');
        rate = Regex.Replace(rate, @"^.*?Speed", "", RegexOptions.IgnoreCase);
        var match = Regex.Match(rate, @"^(?:倍速|[xX×])?(\d{1,2}(?:\.\d{1,2})?)(?:[xX×倍]|倍速)?$");
        if (rate is "倍速" or "正常" or "原速" or "正常速度") rate = "1";
        else rate = match.Groups[1].Value;
        if (!double.TryParse(rate, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double factor)
            || factor is < 0.1 or > 8)
            throw new InvalidDataException($"无法识别倍速「{speed}」，请仅框选倍速数字和 ×。");
        return factor;
    }

    internal static (int? Position, int Total) ParseProgress(string progress)
    {
        if (string.IsNullOrWhiteSpace(progress)) throw new InvalidDataException("未读到时长，请确认进度可见后重新框选。");
        string times = Normalize(progress).Replace('∶', ':').Replace('／', '/').Replace('|', '/').Replace('⁄', '/');
        var parts = times.Split('/');
        if (parts.Length is < 1 or > 2) throw new InvalidDataException("请框选已播放时间 / 总时长，或单独框选总时长。");
        int Seconds(string value)
        {
            if (!Regex.IsMatch(value, @"^(?:[0-9]{1,2}:[0-5][0-9]|[0-9]{1,3}):[0-5][0-9]$"))
                throw new InvalidDataException($"无法识别时长「{progress}」，请框选 00:00 / 12:34 或总时长。");
            return value.Split(':').Aggregate(0, (n, item) => n * 60 + int.Parse(item, CultureInfo.InvariantCulture));
        }
        int total = Seconds(parts[^1]);
        int? position = parts.Length == 2 ? Seconds(parts[0]) : null;
        if (total == 0 || position > total) throw new InvalidDataException("请核对当前进度和总时长。");
        return (position, total);
    }

    internal bool SameEpisode(RecordingPlan next) => Identity == next.Identity && Total == next.Total &&
        Speed == next.Speed && next.Position >= Position;

    internal static readonly TimeSpan NextEpisodeDelay = TimeSpan.FromSeconds(5);

    internal static async Task<RecordingPlan?> NextAsync(Func<Task<RecordingPlan>> scan, HashSet<string> seen,
        CancellationToken stop, TimeSpan? wait = null)
    {
        await Task.Delay(wait ?? NextEpisodeDelay, stop);
        stop.ThrowIfCancellationRequested();

        RecordingPlan? first;
        try { first = await scan(); }
        catch (InvalidDataException) { first = null; }
        var settle = TimeSpan.FromMilliseconds(250);
        if (first == null || seen.Contains(first.Identity))
        {
            await Task.Delay(settle, stop);
            first = await scan();
            if (seen.Contains(first.Identity)) return null;
        }

        await Task.Delay(settle, stop);
        var confirmed = await scan();
        stop.ThrowIfCancellationRequested();
        if (!first.SameEpisode(confirmed)) throw new InvalidDataException("下一集信息不稳定。");
        return confirmed;
    }

    internal string Identity => Normalize(Title).ToUpperInvariant();

    internal string FileName(string folder)
    {
        // Use the full-width equivalents of punctuation reserved by Windows.
        var value = string.Concat(Title.Select(c => c switch
        {
            '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' => (char)(c + 0xFEE0),
            < ' ' => '_',
            _ => c
        })).Trim();
        if (value.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) value = value[..^4].TrimEnd();
        if (value.Length > 120) value = value[..120].TrimEnd();
        if (value.EndsWith('.')) value = value[..^1] + "．";
        if (value.Length == 0) value = RecordingName.Suggest(folder, DateTime.Today);
        for (int i = 1; i <= 9999; i++)
        {
            string candidate = i == 1 ? value : $"{value} ({i})";
            if (File.Exists(Path.Combine(folder, candidate + ".mp4")) || Directory.Exists(Path.Combine(folder, candidate + ".mp4"))) continue;
            try { return RecordingName.Validate(folder, candidate); }
            catch (ArgumentException) when (i == 1 && !value.StartsWith('_')) { value = "_" + value; i = 0; }
        }
        throw new IOException("同名文件过多，请更换保存目录。");
    }
}

internal sealed class RecordingOcr
{
    private OcrEngine? engine;
    private OcrEngine Engine => engine ??= OcrEngine.TryCreateFromUserProfileLanguages()
        ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault(e => e != null)
        ?? throw new InvalidOperationException("请先在 Windows 语言选项中安装文字识别组件。");

    private enum Field { Title, Progress, Speed }

    private async Task<string> Read(Int32Rect area, Field field)
    {
        using var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(area.X, area.Y, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
        return field switch
        {
            Field.Title => await RecognizeTitle(bitmap),
            Field.Speed => await RecognizeSpeed(bitmap),
            _ => await Recognize(bitmap)
        };
    }

    internal async Task<string> RecognizeTitle(Bitmap bitmap)
    {
        string original = await Recognize(bitmap);
        // Tiny marks can disappear during scaling. Retry on the same frame at higher contrast.
        return SelectTitle(original, await Recognize(bitmap, 1, highContrast: true));
    }

    internal static string SelectTitle(string original, string contrast)
    {
        static string Body(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c) && !char.IsPunctuation(c)));
        string title = original;
        if (!original.Any(char.IsLetterOrDigit) ||
            (contrast.Count(char.IsPunctuation) > original.Count(char.IsPunctuation) && Body(original) == Body(contrast)))
            title = contrast;

        // Windows inserts spaces between Chinese OCR tokens, including individual punctuation marks.
        const string marks = "[，。！？：；、（）《》〈〉【】〔〕〖〗“”‘’…—·．]";
        title = Regex.Replace(title, $@"(?<={marks})\s+|\s+(?={marks})", "");
        title = Regex.Replace(title, @"(?<=第)\s+(?=\d)|(?<=\d)\s+(?=[集章节课期部篇])", "");
        return Regex.Replace(title, @"(?<=\d)．(?=\d)", ".");
    }

    // Short strings such as 1.5× can be dropped by the Windows line detector.
    internal async Task<string> RecognizeSpeed(Bitmap bitmap)
    {
        int pad = bitmap.Height * 2;
        using var sample = new Bitmap(bitmap.Width + pad, bitmap.Height);
        using (var graphics = Graphics.FromImage(sample))
        {
            var background = bitmap.GetPixel(0, 0);
            graphics.Clear(Color.FromArgb(255, background));
            using var font = new Font("Segoe UI", bitmap.Height * .5f, GraphicsUnit.Pixel);
            graphics.DrawString("Speed", font, background.GetBrightness() < .5f ? Brushes.White : Brushes.Black, 1, bitmap.Height * .1f);
            graphics.DrawImageUnscaled(bitmap, pad, 0);
        }
        foreach (int zoom in new[] { 2, 3, 1 })
        {
            var recognized = await Recognize(sample, zoom);
            if (!recognized.Contains("Speed", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                RecordingPlan.ParseSpeed(recognized);
                return recognized;
            }
            catch (InvalidDataException) { }
        }
        return await Recognize(bitmap, 1);
    }

    internal async Task<string> Recognize(Bitmap bitmap, int zoom = 3, bool highContrast = false)
    {
        int scale = Math.Min(zoom, (int)OcrEngine.MaxImageDimension / Math.Max(bitmap.Width, bitmap.Height));
        if (scale < 1) throw new InvalidDataException("文字区域过大，请只框选一行文字。");
        using var zoomed = new Bitmap(bitmap.Width * scale, bitmap.Height * scale, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(zoomed))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(bitmap, 0, 0, zoomed.Width, zoomed.Height);
        }
        var pixels = new byte[zoomed.Width * zoomed.Height * 4];
        var data = zoomed.LockBits(new Rectangle(Point.Empty, zoomed.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { Marshal.Copy(data.Scan0, pixels, 0, pixels.Length); }
        finally { zoomed.UnlockBits(data); }
        if (highContrast)
        {
            bool dark = bitmap.GetPixel(0, 0).GetBrightness() < .5f;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                // Use the center subpixel so ClearType color fringes don't thicken small dots.
                bool ink = dark ? pixels[i + 1] > 112 : pixels[i + 1] < 143;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = ink ? (byte)0 : (byte)255;
            }
        }
        using var input = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Bgra8,
            zoomed.Width, zoomed.Height, BitmapAlphaMode.Ignore);
        var result = await Engine.RecognizeAsync(input);
        return Regex.Replace(result.Text, @"(?<=[\u3400-\u9fff])\s+(?=[\u3400-\u9fff])", "").Trim();
    }

    public async Task<RecordingPlan> Scan(RecordingAreas areas, bool name, bool timed, string fallback,
        string? manualProgress = null, string? manualSpeed = null)
    {
        var title = name ? await Read(areas.Title, Field.Title) : fallback;
        var speed = timed ? manualSpeed ?? await Read(areas.Speed, Field.Speed) : "";
        var progress = timed ? manualProgress ?? await Read(areas.Progress, Field.Progress) : "";
        if (timed && (string.IsNullOrWhiteSpace(speed) || string.IsNullOrWhiteSpace(progress)))
            throw new InvalidDataException("未读到倍速或时长，请保持播放控件可见并检查选区。");
        return RecordingPlan.Parse(title, progress, speed);
    }

    internal async Task<string> PreviewTitle(Int32Rect area) => RecordingPlan.ParseTitle(await Read(area, Field.Title));

    internal async Task<string> PreviewProgress(Int32Rect area)
    {
        var (position, total) = RecordingPlan.ParseProgress(await Read(area, Field.Progress));
        static string Format(int seconds) => seconds >= 3600
            ? $"{seconds / 3600}:{seconds % 3600 / 60:00}:{seconds % 60:00}"
            : $"{seconds / 60:00}:{seconds % 60:00}";
        return position is int elapsed ? $"{Format(elapsed)} / {Format(total)}" : Format(total);
    }

    internal async Task<string> PreviewSpeed(Int32Rect area)
    {
        var speed = await Read(area, Field.Speed);
        if (string.IsNullOrWhiteSpace(speed)) throw new InvalidDataException("未读到倍速，请确认倍速可见后重新框选。");
        return RecordingPlan.ParseSpeed(speed).ToString("0.##", CultureInfo.InvariantCulture) + "×";
    }
}
