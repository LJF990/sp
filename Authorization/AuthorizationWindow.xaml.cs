using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace SecureVideo.Authorization;

public partial class AuthorizationWindow : Window
{
    public AuthorizationWindow() => InitializeComponent();

    private void OpenPlayer(object sender, RoutedEventArgs e)
    {
        try
        {
            using var registry = Registry.CurrentUser.CreateSubKey(@"Software\SecureVideo\Player");
            var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "SecureVideoPlayer", "Player.exe");
            string? player = registry.GetValue("Path") as string;
            if (!File.Exists(player)) player = standard;
            if (!File.Exists(player))
            {
                var picker = new OpenFileDialog { Title = "请选择新版播放器 Player.exe",
                    Filter = "播放器 (Player.exe)|Player.exe" };
                if (picker.ShowDialog(this) != true) return;
                player = picker.FileName;
                if (!Path.GetFileName(player).Equals("Player.exe", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("请选择播放器的 Player.exe。");
                registry.SetValue("Path", player);
            }
            using var process = Process.Start(new ProcessStartInfo(player) { UseShellExecute = true });
            Status.Text = "已打开播放器。";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }
}
