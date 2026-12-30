using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SecureVideo.Player;

internal sealed class PlaybackPasswordDialog : Window
{
    private readonly PasswordBox first;
    private readonly PasswordBox? next;
    private readonly PasswordBox? confirmation;

    public string CurrentPassword => first.Password;

    public PlaybackPasswordDialog(Window owner, OfflinePlaybackPassword? settings = null, bool memberAccount = false)
    {
        Owner = owner;
        bool change = settings is not null;
        bool configured = settings?.IsConfigured == true;
        Title = change ? "修改本机播放密码" : memberAccount ? "确认成员身份" : "解锁加密视频";
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        Width = 390;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = owner.Background;
        Foreground = owner.Foreground;
        FontFamily = owner.FontFamily;
        FontSize = owner.FontSize;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/Player;component/Theme.xaml", UriKind.Relative)
        });
        SourceInitialized += (_, _) =>
        {
            if (!Security.ProtectWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle))
                Close();
        };

        var panel = new StackPanel { Margin = new Thickness(22) };
        Content = panel;
        var hint = new TextBlock
        {
            Text = change ? "密码仅在本设备生效。设置后，播放已授权的加密视频时需要输入密码。"
                : memberAccount ? "请输入当前成员账号的登录密码。" : "请输入本机播放密码。",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };
        panel.Children.Add(hint);
        first = AddPassword(panel, configured ? "旧密码" : change ? "新密码（至少 3 位）" :
            memberAccount ? "账号密码" : "播放密码");
        if (change)
        {
            if (configured) next = AddPassword(panel, "新密码（至少 3 位）");
            confirmation = AddPassword(panel, "确认新密码");
        }

        var error = new TextBlock { Foreground = Brushes.Crimson, TextWrapping = TextWrapping.Wrap };
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        panel.Children.Add(buttons);
        var cancel = new Button { Content = "取消", IsCancel = true, Margin = new Thickness(0, 8, 8, 0) };
        var submit = new Button { Content = change ? "保存" : memberAccount ? "确认" : "解锁",
            IsDefault = true, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(submit);
        submit.Click += async (_, _) =>
        {
            if (settings is null)
            {
                DialogResult = true;
                return;
            }
            string? current = configured ? first.Password : null;
            string replacement = next?.Password ?? first.Password;
            string confirmed = confirmation!.Password;
            panel.IsEnabled = false;
            try
            {
                await Task.Run(() => settings.Change(current, replacement, confirmed));
                if (IsVisible) DialogResult = true;
            }
            catch (Exception failure) { error.Text = failure.Message; }
            finally { panel.IsEnabled = true; }
        };
        Loaded += (_, _) => first.Focus();
    }

    private static PasswordBox AddPassword(StackPanel panel, string label)
    {
        var box = new PasswordBox { MaxLength = Protocol.MaximumPasswordLength, MinHeight = 38,
            Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(new Label { Content = label, Target = box });
        panel.Children.Add(box);
        return box;
    }

    public void Clear() { first.Clear(); next?.Clear(); confirmation?.Clear(); }
}
