using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using SecureVideo.Server;

namespace SecureVideo.Player;

public partial class MainWindow
{
    private bool accountMode;
    private string[] videoPaths = [];
    private string? requestPath;
    private OfflineAdministrator.ManagedAccount? recipient;

    private void AccountActionsClick(object sender, RoutedEventArgs e)
    {
        if (ManagedAccounts.SelectedItem is not OfflineAdministrator.ManagedAccount target)
        {
            Status.Text = "请先选择账号。";
            return;
        }
        ToggleAccount.Content = target.Enabled ? "停用" : "启用";
        BubbleName.Text = target.Account;
        AccountBubble.IsOpen = true;
        ToggleAccount.Focus();
    }

    private async void DeleteAccountClick(object sender, RoutedEventArgs e)
    {
        AccountBubble.IsOpen = false;
        if (ManagedAccounts.SelectedItem is not OfflineAdministrator.ManagedAccount target) return;
        if (MessageBox.Show(this, $"确定删除账号「{target.Account}」？\n删除后无法恢复，也无法收回已发出的离线权限。",
            "删除账号", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await RunAdminAsync(async (actor, ct) =>
        {
            await Task.Run(() => administrator.Delete(actor, target.Account), ct);
            RefreshManagedAccounts(actor);
            return "已删除账号 " + target.Account;
        });
    }

    private void OpenAccountDrawer(object sender, RoutedEventArgs e) => OpenGrant(true);
    private void OpenPersonalDrawer(object sender, RoutedEventArgs e) => OpenGrant(true, true);
    private void OpenFileDrawer(object sender, RoutedEventArgs e) => OpenGrant(false);

    private async void OpenMemberPhoneAccount(object sender, RoutedEventArgs e)
    {
        var current = member;
        var local = localMember;
        if ((current == null && local == null) || recordingActive || GrantOverlay.IsVisible) return;
        DrawerTitle.Text = "我的手机播放账号";
        GrantOptions.Visibility = Visibility.Collapsed;
        GrantConfirm.Visibility = Visibility.Collapsed;
        GrantFeedback.Text = "正在准备手机账号…";
        PresentGrantDrawer();
        GrantOverlay.IsEnabled = false;
        try
        {
            string code;
            DateTimeOffset expires;
            if (local != null)
            {
                (code, expires) = await Task.Run(() => administrator.IssueMemberPhoneAccount(local, current, null, issuer), lifetime.Token);
            }
            else
            {
                expires = current!.Expires;
                try { code = current.ExportForPhone(); }
                catch (InvalidOperationException) when (administrator.HasLocalVault)
                {
                    var dialog = new PlaybackPasswordDialog(this, memberAccount: true);
                    string password;
                    try
                    {
                        if (dialog.ShowDialog() != true)
                        {
                            GrantFeedback.Text = "已取消生成手机账号。";
                            return;
                        }
                        password = dialog.CurrentPassword;
                    }
                    finally { dialog.Clear(); }
                    (code, expires) = await Task.Run(() => administrator.IssueMemberPhoneAccount(null, current, password, issuer), lifetime.Token);
                }
            }
            if (lifetime.IsCancellationRequested || !ReferenceEquals(current, member) || !ReferenceEquals(local, localMember)) return;
            ShowGeneratedAccount(code);
            GrantFeedback.Text = $"{OfflineTerm.Describe(expires)}。在手机登录时导入 TXT 或粘贴完整账号，再输入原密码。";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            GrantFeedback.Text = error.Message;
        }
        finally { GrantOverlay.IsEnabled = true; }
        if (GrantAccountResult.IsVisible)
        {
            GeneratedAccount.Focus();
            GeneratedAccount.SelectAll();
        }
    }

    private void OpenGrant(bool account, bool personal = false)
    {
        if (session?.IsAdministrator != true || adminCancellation != null) return;
        var target = ManagedAccounts.SelectedItem as OfflineAdministrator.ManagedAccount;
        if (!personal && target is not { IsAdministrator: false, Enabled: true })
        {
            Status.Text = "请先选择一位已启用的普通成员。";
            return;
        }
        recipient = personal ? null : target;
        accountMode = account;
        DrawerTitle.Text = personal ? "生成我的手机播放账号" : account ? "生成离线账号" : "签发授权文件";
        GrantName.Text = personal ? "本人使用 · 仅限播放" : "普通成员  ·  " + target!.Account;
        GrantHelp.Text = personal ? "仅供本人使用。首次在手机粘贴完整 SV1- 账号，输入本人的登录密码。请勿转发或分享密码。" :
            account ? "将生成的账号发给成员，配合创建时设置的密码登录。相同账号可在多台设备激活。" :
            "仅限申请设备使用。请选择视频和成员发来的设备申请文件。";
        GrantConfirm.Content = account ? "生成离线账号" : "签发并保存授权文件";
        GrantConfirm.Visibility = Visibility.Visible;
        GrantOptions.Visibility = Visibility.Visible;
        GrantOptions.IsEnabled = true;
        GrantFeedback.Text = "";
        TermDays.IsChecked = true;
        LicenseDays.Text = "30";
        SharedAccountExpiry.IsChecked = true;
        GrantDate.DisplayDateStart = DateTime.Today;
        GrantDate.DisplayDateEnd = DateTime.Today.AddDays(3649);
        GrantDate.SelectedDate = DateTime.Today.AddDays(29);
        AllMyVideos.Visibility = account ? Visibility.Visible : Visibility.Collapsed;
        AllMyVideos.IsChecked = account;
        RequestSelection.Visibility = account ? Visibility.Collapsed : Visibility.Visible;
        RequestLabel.Text = "尚未选择设备申请";
        GrantVideos.ItemsSource = null;
        UpdateOptions();
        PresentGrantDrawer();
        LicenseDays.Focus();
        LicenseDays.SelectAll();
    }

    private void PresentGrantDrawer()
    {
        LayoutRoot.IsEnabled = false;
        GrantOverlay.Visibility = Visibility.Visible;
        DrawerOffset.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(446, 0,
            TimeSpan.FromMilliseconds(210)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void GrantOptionsClick(object sender, RoutedEventArgs e) => UpdateOptions();
    private void UpdateOptions()
    {
        GrantFeedback.Text = "";
        LicenseDays.Visibility = TermDays.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GrantDate.Visibility = TermDate.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SharedAccountExpiry.Visibility = accountMode && TermDays.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TermNote.Text = TermDays.IsChecked == true
            ? (!accountMode || SharedAccountExpiry.IsChecked == true
                ? "1–3650 天，自签发时刻起算。"
                : "1–3650 天，每台设备首次登录当天算第 1 天。")
            : TermDate.IsChecked == true ? "含所选日期，按签发电脑所在时区计算。" : "永久有效，无需续期。";
        GrantSelection.Visibility = AllMyVideos.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CloseGrantClick(object sender, RoutedEventArgs e) => CloseGrant();
    private void GrantBackdropClick(object sender, MouseButtonEventArgs e) => CloseGrant();
    private void CloseGrant()
    {
        if (adminCancellation != null || !GrantOverlay.IsEnabled) return;
        GrantOverlay.Visibility = Visibility.Collapsed;
        LayoutRoot.IsEnabled = true;
        GeneratedAccount.Clear();
        GrantAccountResult.Visibility = Visibility.Collapsed;
        recipient = null;
        videoPaths = [];
        requestPath = null;
        ManagedAccounts.Focus();
    }

    private void PickGrantVideos(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "加密视频 (*.svideo)|*.svideo", Multiselect = true };
        if (picker.ShowDialog(this) != true) return;
        videoPaths = picker.FileNames;
        GrantVideos.ItemsSource = videoPaths.Select(Path.GetFileName).ToArray();
        GrantFeedback.Text = "";
    }

    private void PickGrantRequest(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "设备申请 (*.svrequest)|*.svrequest" };
        if (picker.ShowDialog(this) != true) return;
        requestPath = picker.FileName;
        RequestLabel.Text = picker.SafeFileName;
        GrantFeedback.Text = "";
    }

    private void ShowGeneratedAccount(string code)
    {
        GeneratedAccount.Text = code;
        GrantOptions.IsEnabled = false;
        GrantConfirm.Visibility = Visibility.Collapsed;
        GrantAccountResult.Visibility = Visibility.Visible;
    }

    internal async Task<string> CopyGeneratedAccountAsync(Action<string> copy, CancellationToken token)
    {
        string code = GeneratedAccount.Text;
        // Clipboard ownership is often released as soon as the other application finishes copying.
        const int clipboardBusy = unchecked((int)0x800401D0);
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                copy(code);
                return recipient == null
                    ? "已复制本人播放账号。请在手机登录时粘贴完整账号，并输入本人的密码。"
                    : $"已复制 {recipient.Account} 的离线账号。请将完整账号和成员密码分别告知对方。";
            }
            catch (ExternalException error) when (error.HResult == clipboardBusy && attempt < 3)
            {
                await Task.Delay(150 * (attempt + 1), token);
            }
            catch (ExternalException)
            {
                return "暂时无法复制，请重试或导出 TXT。";
            }
        }
    }

    private async void CopyGeneratedAccountClick(object sender, RoutedEventArgs e)
    {
        if (GeneratedAccount.Text.Length == 0 || !GrantOverlay.IsEnabled) return;
        GrantOverlay.IsEnabled = false;
        try
        {
            GrantFeedback.Text = Status.Text = await CopyGeneratedAccountAsync(Clipboard.SetText, lifetime.Token);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { GrantOverlay.IsEnabled = true; }
        CopyGeneratedAccount.Focus();
    }

    private void SaveGeneratedAccountClick(object sender, RoutedEventArgs e)
    {
        string code = GeneratedAccount.Text;
        if (code.Length == 0) return;
        var output = new SaveFileDialog
        {
            Filter = "文本文件 (*.txt)|*.txt",
            DefaultExt = ".txt",
            FileName = "离线播放账号"
        };
        if (output.ShowDialog(this) != true) return;
        try
        {
            OfflineLicenseStore.WriteFile(output.FileName, System.Text.Encoding.UTF8.GetBytes(code));
            GrantFeedback.Text = Status.Text = "已保存完整离线账号。请妥善保管文本文件。";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GrantFeedback.Text = "无法保存账号文件。请选择其他位置后重试。";
        }
    }

    private async void ConfirmGrantClick(object sender, RoutedEventArgs e)
    {
        if (GrantOverlay.Visibility != Visibility.Visible || adminCancellation != null) return;
        var target = recipient;
        if (!accountMode && target == null) return;
        int days = 0;
        DateTimeOffset? end = null;
        bool all = accountMode && AllMyVideos.IsChecked == true;
        string? destination = null;
        GrantFeedback.Text = "";
        if (TermDays.IsChecked == true && (!int.TryParse(LicenseDays.Text, out days) || days is < 1 or > 3650))
        {
            GrantFeedback.Text = "请输入 1–3650 之间的天数。";
            return;
        }
        if (TermDate.IsChecked == true)
        {
            if (GrantDate.SelectedDate is not { } day || day < DateTime.Today || day > DateTime.Today.AddDays(3649))
            {
                GrantFeedback.Text = "请选择今天起 3650 天内的截止日期。";
                return;
            }
            end = new DateTimeOffset(day.Date.AddDays(1));
        }
        bool sharedExpiry = accountMode && TermDays.IsChecked == true && SharedAccountExpiry.IsChecked == true;
        if (!all && videoPaths.Length == 0) { GrantFeedback.Text = "请先选择要授权的视频。"; return; }
        if (!accountMode)
        {
            if (requestPath == null) { GrantFeedback.Text = "请选择设备申请文件。"; return; }
            var output = new SaveFileDialog { Filter = "离线授权 (*.svlicense)|*.svlicense",
                DefaultExt = ".svlicense", FileName = "视频播放授权" };
            if (output.ShowDialog(this) != true) return;
            destination = output.FileName;
            if (!Path.GetExtension(destination).Equals(".svlicense", StringComparison.OrdinalIgnoreCase))
            {
                GrantFeedback.Text = "授权文件的扩展名须为 .svlicense。";
                return;
            }
        }
        bool savedLicense = false;
        GrantOverlay.IsEnabled = false;
        try
        {
            await RunAdminAsync(async (admin, ct) =>
            {
                var code = await Task.Run(() =>
                {
                    var ids = new HashSet<Guid>();
                    if (!all)
                        foreach (var video in videoPaths)
                        {
                            ct.ThrowIfCancellationRequested();
                            using var input = File.OpenRead(video);
                            ids.Add(VideoHeader.Read(input).MediaId);
                        }
                    if (accountMode)
                        return administrator.IssueAccount(admin, target?.Account, all ? null : ids,
                            sharedExpiry ? 0 : days, sharedExpiry ? DateTimeOffset.UtcNow.AddDays(days) : end, issuer);
                    using var request = File.OpenRead(requestPath!);
                    using var device = OfflineLicense.OpenDeviceRequest(request);
                    var bytes = administrator.Issue(admin, target!.Account, ids, days, issuer, device, end);
                    try
                    {
                        ct.ThrowIfCancellationRequested();
                        OfflineLicenseStore.WriteFile(destination!, bytes);
                        return null;
                    }
                    finally { CryptographicOperations.ZeroMemory(bytes); }
                }, ct);
                ct.ThrowIfCancellationRequested();
                if (code == null)
                {
                    savedLicense = true;
                    return $"授权文件已保存到 {destination}";
                }

                ShowGeneratedAccount(code);
                GrantFeedback.Text = "账号已生成。可复制完整账号或导出 TXT，在手机登录时使用。";
                return GrantFeedback.Text;
            });
        }
        finally { GrantOverlay.IsEnabled = true; }
        if (savedLicense) CloseGrant();
        else if (GrantAccountResult.IsVisible)
        {
            GeneratedAccount.Focus();
            GeneratedAccount.SelectAll();
        }
    }
}
