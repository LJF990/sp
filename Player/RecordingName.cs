using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace SecureVideo.Player;

internal static class RecordingName
{
    public static string Suggest(string folder, DateTime date)
    {
        string prefix = date.ToString("yyyyMMdd_", CultureInfo.InvariantCulture);
        long highest = 0;
        if (Directory.Exists(folder))
        {
            foreach (string file in Directory.EnumerateFiles(folder, prefix + "*.mp4"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.Length > prefix.Length && long.TryParse(name.AsSpan(prefix.Length),
                    NumberStyles.None, CultureInfo.InvariantCulture, out long index))
                    highest = Math.Max(highest, index);
            }
        }
        return prefix + checked(highest + 1).ToString("D3", CultureInfo.InvariantCulture);
    }

    public static string Validate(string folder, string input)
    {
        string name = input.Trim();
        if (name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name = name[..^4].TrimEnd();
        if (name.Length == 0) throw new ArgumentException("请输入视频名称。");
        if (name.Length > 251 || name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            Regex.IsMatch(name.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]|CONIN\$|CONOUT\$)$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new ArgumentException("视频名称无效，请使用简短的文件名，不要包含路径。");
        string file = name + ".mp4";
        string path = Path.Combine(folder, file);
        if (File.Exists(path) || Directory.Exists(path))
            throw new ArgumentException("已有同名文件，请修改名称或更改目录。");
        return file;
    }
}
