namespace SecureVideo;

public static class VideoResolution
{
    public static (int Width, int Height) Fit(int width, int height, int maxWidth, int maxHeight)
    {
        if (width < 1 || height < 1 || maxWidth < 1 || maxHeight < 1)
            throw new ArgumentOutOfRangeException(nameof(width), "视频和输出尺寸必须为正数。");
        double scale = Math.Min((double)maxWidth / width, (double)maxHeight / height);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    public static string Describe(int width, int height)
    {
        string size = $"{width} × {height}";
        int longEdge = Math.Max(width, height);
        return (longEdge, Math.Min(width, height)) switch
        {
            (960, 540) => $"540p ({size})",
            (1280, 720) => $"720p ({size})",
            (1920, 1080) => $"1080p ({size})",
            (2048, 1080) or (2560, 1440) => $"2K ({size})",
            _ => size
        };
    }
}
