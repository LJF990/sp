using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Shell;
using Microsoft.Win32;
using SecureVideo.Server;

namespace SecureVideo.Player;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer controlsIdleTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private sealed record PlayerSession(Guid Subject, bool IsAdministrator, bool IsProgrammer = false);
    private readonly OfflineAdministrator administrator = new();
    private readonly string issuer = ReadIssuer();
    private OfflineLicenseStore? licenses;
    private PlayerSession? session;
    private OfflineMember? member;
    private OfflineAdministrator.LocalLogin? localMember;
    private readonly DispatcherTimer memberTimer = new() { Interval = TimeSpan.FromSeconds(15) };

    private void StartMember(OfflineMember loggedIn)
    {
        member = loggedIn;
        session = new(Guid.Empty, false);
        memberTimer.Start();
        UpdateLayoutState();
        Status.Text = $"{member.Name} 已离线登录 · {member.Remaining}";
    }

    private void CheckMember(object? sender, EventArgs e)
    {
        if (member == null && localMember == null) return;
        try
        {
            if (member is { } account)
            {
                account.CheckDate();
                RoleName.Text = account.Remaining;
            }
            if (localMember is { } local)
                administrator.CheckLocalMember(local);
        }
        catch (Exception error)
        {
            if (GrantOverlay.IsVisible && GrantOptions.Visibility == Visibility.Collapsed)
            {
                GeneratedAccount.Clear();
                GrantAccountResult.Visibility = Visibility.Collapsed;
                GrantFeedback.Text = error.Message;
            }
            LogoutClick(this, new RoutedEventArgs());
            Status.Text = error.Message;
        }
    }

    private CancellationTokenSource? playbackCancellation;
    private Task? activePlayback;
    private int playbackRequest;
    private bool scanningFolder;
    private readonly List<PlaylistEntry> playlist = [];
    private Playback? playback;
    private CancellationTokenSource? adminCancellation;
    private WriteableBitmap? surface;
    private GpuVideoSurface? gpuSurface;
    private nint window;
    private bool protectedWindow;
    private bool seeking;
    private bool updating;
    private bool ffmpegLoaded;
    private double toolsWidth = 338;
    private bool sidePanelCollapsed;

    private static readonly double[] Speeds = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];
    private bool muted;
    private bool fullscreen;
    private bool offlinePlayback;
    private string? outputFolder;
    private WindowState previousWindowState;
    private WindowStyle previousWindowStyle;
    private WindowChrome? previousWindowChrome;
    private ResizeMode previousResizeMode;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += CenterInitialWindow;
        foreach (double speed in Speeds)
            Speed.Items.Add(speed.ToString("0.##", CultureInfo.InvariantCulture) + "×");
        Speed.SelectedIndex = Array.IndexOf(Speeds, 1);
        UpdateOutputFolderLabel();
        memberTimer.Tick += CheckMember;
        controlsIdleTimer.Tick += OnPlaybackControlsIdle;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        window = new WindowInteropHelper(this).Handle;
        FitInitialWindow();
        protectedWindow = Security.ProtectWindow(window);
        Protection.Text = protectedWindow ? "录屏保护已启用" : "录屏保护不可用";
        if (!protectedWindow)
        {
            ProtectionBadge.Background = new SolidColorBrush(Color.FromRgb(255, 238, 241));
            Protection.Foreground = new SolidColorBrush(Color.FromRgb(156, 30, 58));
        }
        try
        {
            if (!protectedWindow) throw new InvalidOperationException("当前 Windows 会话无法保护播放窗口。");
            licenses = new OfflineLicenseStore(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SecureVideo", "OfflineLicenses"), issuer, OpenOfflineDevice);
            LoginButton.IsEnabled = true;
            ImportButton.IsEnabled = GuestButton.IsEnabled = true;
            if (licenses.RestoreLast() is not null)
            {
                session = new(Guid.Empty, false);
                UpdateLayoutState();
                Status.Text = "";
            }
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void FitInitialWindow()
    {
        var workArea = MonitorWorkArea.GetBounds(window, workArea: true);
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = workArea is { } pixels ? pixels.Width / dpi.DpiScaleX : SystemParameters.WorkArea.Width;
        double height = workArea is { } screen ? screen.Height / dpi.DpiScaleY : SystemParameters.WorkArea.Height;
        MinWidth = Math.Min(MinWidth, width);
        MinHeight = Math.Min(MinHeight, height);
        Width = Math.Clamp(width * 0.85, MinWidth, width);
        Height = Math.Clamp(height * 0.85, MinHeight, height);
    }

    private void CenterInitialWindow(object sender, RoutedEventArgs e)
    {
        Loaded -= CenterInitialWindow;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (IsVisible && WindowState == WindowState.Normal)
                MonitorWorkArea.CenterWindow(window);
        });
    }

    private static RSA OpenOfflineDevice()
    {
        using var key = AuthorizationClient.OpenDevice("SecureVideo.OfflineDevice.v1");
        return new RSACng(key);
    }

    private void ExportDeviceClick(object sender, RoutedEventArgs e)
    {
        if (licenses is null) return;
        var save = new SaveFileDialog { Filter = "设备申请 (*.svrequest)|*.svrequest", DefaultExt = ".svrequest", FileName = "设备申请" };
        if (save.ShowDialog(this) != true) return;
        try
        {
            using var device = OpenOfflineDevice();
            OfflineLicenseStore.WriteFile(save.FileName, device.ExportSubjectPublicKeyInfo());
            Status.Text = "已保存设备申请文件，请发给管理员。";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private static string ReadIssuer()
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream("SecureVideo.OfflineIssuer");
        if (stream is null) return "";
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private void GuestClick(object sender, RoutedEventArgs e)
    {
        session = new(Guid.Empty, false);
        UpdateLayoutState();
        Status.Text = "可直接播放本地视频，或导入授权后播放加密视频。";
    }

    private void ImportLicenseClick(object sender, RoutedEventArgs e)
    {
        if (licenses is null) return;
        var picker = new OpenFileDialog { Filter = "离线授权 (*.svlicense)|*.svlicense" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (!Path.GetExtension(picker.FileName).Equals(".svlicense", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 .svlicense 授权文件，原有授权保持不变。");
            using var file = File.OpenRead(picker.FileName);
            var permission = licenses.Import(file);
            session ??= new(Guid.Empty, false);
            UpdateLayoutState();
            Status.Text = $"已导入 {permission.Videos.Count} 部视频的授权，{OfflineTerm.Describe(permission.Expires)}。";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void ChangePlaybackPasswordClick(object sender, RoutedEventArgs e)
    {
        if (licenses is not { } store || session?.IsAdministrator == true) return;
        try
        {
            playbackRequest++;
            playbackCancellation?.Cancel();
            if (activePlayback is { } running) await running;
            var dialog = new PlaybackPasswordDialog(this, store.PlaybackPassword);
            try
            {
                if (dialog.ShowDialog() == true) Status.Text = "本机播放密码已保存。";
            }
            finally { dialog.Clear(); }
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async Task<(byte[] Key, DateTimeOffset Expires, string Author)> OpenMemberVideo(
        OfflineLicenseStore store, Guid video, CancellationToken token, Task startSignal)
    {
        var account = member;
        var local = localMember;
        (byte[] Key, DateTimeOffset Expires, string Author) Open(string? password)
        {
            if (local == null) return store.Open(video, password, account);
            store.PlaybackPassword.Verify(password);
            var expires = administrator.CheckLocalMember(local);
            var access = administrator.OpenLocalMember(local, video) ??
                (account != null ? store.Open(video, password, account) : store.OpenForLocalMember(video, local.Name, password));
            if (account != null && account.Expires < expires) expires = account.Expires;
            return (access.Key, access.Expires < expires ? access.Expires : expires, access.Author);
        }
        try { return await Task.Run(() => Open(null), token); }
        catch (PlaybackPasswordRequiredException)
        {
            token.ThrowIfCancellationRequested();
            await startSignal;
            token.ThrowIfCancellationRequested();
            var dialog = new PlaybackPasswordDialog(this);
            try
            {
                if (dialog.ShowDialog() != true) throw new OperationCanceledException("已取消解锁。");
                token.ThrowIfCancellationRequested();
                string password = dialog.CurrentPassword;
                return await Task.Run(() => Open(password), token);
            }
            finally { dialog.Clear(); }
        }
    }

    private int loginGeneration;

    private void ShowLoginClick(object sender, RoutedEventArgs e)
    {
        if (session?.IsAdministrator == true || member != null || localMember != null ||
            playbackCancellation != null || recordingActive) return;
        RememberAccount.IsChecked = true;
        LoginOverlay.Visibility = Visibility.Visible;
        LoginOverlay.UpdateLayout();
        LayoutRoot.IsEnabled = false;
        try { LoadLoginAccounts(); }
        catch (Exception error)
        {
            ShowLoginAccounts([], manualEntry: true);
            LoginMessage.Text = "无法读取账号记录。" + error.Message;
        }
        if (Account.IsVisible) Account.Focus();
        else Password.Focus();
    }

    private void LoadLoginAccounts(bool manualEntry = false)
    {
        var choices = licenses?.Accounts.GetRememberedAccounts()
            .DistinctBy(account => Protocol.Account(account.Name)).ToList() ?? [];
        ShowLoginAccounts(choices, manualEntry);
    }

    private void ShowLoginAccounts(List<RememberedAccount> choices, bool manualEntry)
    {
        choices.Add(new("使用其他账号", ""));
        SavedAccounts.ItemsSource = choices;
        SavedAccounts.SelectedIndex = manualEntry ? choices.Count - 1 : 0;
        SavedAccountRow.Visibility = choices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ForgetAccountClick(object sender, RoutedEventArgs e)
    {
        if (licenses is null || SavedAccounts.SelectedItem is not RememberedAccount { Account.Length: > 0 } selected) return;
        try
        {
            licenses.Accounts.HideRememberedAccount(selected.Name);
            LoadLoginAccounts(manualEntry: true);
            RememberAccount.IsChecked = false;
            LoginMessage.Text = "已移除下拉记录，可以手动输入账号和密码。";
            Account.Focus();
        }
        catch (Exception error) { LoginMessage.Text = error.Message; }
    }

    private void SavedAccountChanged(object sender, SelectionChangedEventArgs e)
    {
        var selection = SavedAccounts.SelectedItem as RememberedAccount;
        var enteringAccount = string.IsNullOrEmpty(selection?.Account);
        Account.Visibility = NewAccountHint.Visibility =
            enteringAccount ? Visibility.Visible : Visibility.Collapsed;
        ForgetAccountButton.IsEnabled = !enteringAccount;
        RememberAccount.IsChecked = true;
        Account.Clear();
        ClearLoginPassword();
        LoginMessage.Text = "";
    }

    private void ImportAccountTextClick(object sender, RoutedEventArgs e)
    {
        if (!LoginOverlay.IsVisible || !LoginButton.IsEnabled) return;
        var picker = new OpenFileDialog { Title = "导入离线账号", Filter = "账号文本 (*.txt)|*.txt" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            if (!Path.GetExtension(picker.FileName).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择电脑导出的账号 TXT 文件。");
            using var input = File.OpenRead(picker.FileName);
            FillLoginFromText(input);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            LoginMessage.Text = error.Message;
        }
    }

    private void FillLoginFromText(Stream input)
    {
        string code = OfflineAccountStore.ReadTextCode(input);
        SavedAccounts.SelectedIndex = SavedAccounts.Items.Count - 1;
        Account.Text = code;
        ClearLoginPassword();
        LoginMessage.Text = "账号已填入，请输入账号密码。";
        Password.Focus();
    }

    private void CloseLoginClick(object sender, RoutedEventArgs e)
    {
        loginGeneration++;
        Account.Clear();
        ClearLoginPassword();
        LoginMessage.Text = "";
        LoginOverlay.Visibility = Visibility.Collapsed;
        LayoutRoot.IsEnabled = true;
        LoginButton.IsEnabled = licenses is not null;
        ImportAccountTextButton.IsEnabled = true;
        SavedAccountRow.IsEnabled = Account.IsEnabled = RememberAccount.IsEnabled = true;
        if (session is null) ShowLoginButton.Focus();
    }

    private void TogglePasswordClick(object sender, RoutedEventArgs e)
    {
        bool revealed = PasswordEye.IsChecked == true;
        if (revealed)
        {
            VisiblePassword.Text = Password.Password;
            Password.Clear();
            UpdatePasswordVisibility(true);
            VisiblePassword.Focus();
            VisiblePassword.CaretIndex = VisiblePassword.Text.Length;
        }
        else
        {
            Password.Password = VisiblePassword.Text;
            VisiblePassword.Clear();
            UpdatePasswordVisibility(false);
            Password.Focus();
        }
    }

    private void UpdatePasswordVisibility(bool revealed)
    {
        VisiblePassword.Visibility = revealed ? Visibility.Visible : Visibility.Collapsed;
        Password.Visibility = revealed ? Visibility.Collapsed : Visibility.Visible;
        string action = revealed ? "隐藏密码" : "显示密码";
        PasswordEye.ToolTip = action;
        AutomationProperties.SetName(PasswordEye, action);
    }

    private void ClearLoginPassword()
    {
        Password.Clear();
        VisiblePassword.Clear();
        PasswordEye.IsChecked = false;
        UpdatePasswordVisibility(false);
    }

    private async void LoginClick(object sender, RoutedEventArgs e)
    {
        if (LoginOverlay.Visibility != Visibility.Visible || !LoginButton.IsEnabled) return;
        string password = PasswordEye.IsChecked == true ? VisiblePassword.Text : Password.Password;
        var selection = SavedAccounts.SelectedItem as RememberedAccount;
        var existing = !string.IsNullOrEmpty(selection?.Account);
        var account = existing ? selection!.Account : Account.Text;
        if (string.IsNullOrWhiteSpace(account) || password.Length == 0)
        {
            LoginMessage.Text = "请输入账号和密码。";
            return;
        }
        int generation = ++loginGeneration;
        LoginButton.IsEnabled = SavedAccountRow.IsEnabled = Account.IsEnabled = RememberAccount.IsEnabled = false;
        ImportAccountTextButton.IsEnabled = false;
        LoginMessage.Text = "正在验证账号…";
        bool remember = RememberAccount.IsChecked == true;
        ClearLoginPassword();
        try
        {
            var store = licenses!.Accounts;
            var name = existing ? selection!.Name : account;
            var local = OfflineAccountStore.IsCode(name) ? null :
                await Task.Run(() => administrator.LoginLocal(name, password, administratorsOnly: selection?.IsAdministrator == true), lifetime.Token);
            if (lifetime.IsCancellationRequested || generation != loginGeneration) return;
            if (local is { IsAdministrator: false } registered)
            {
                var issued = await Task.Run(() => administrator.FindIssuedAccount(registered), lifetime.Token);
                if (lifetime.IsCancellationRequested || generation != loginGeneration) return;
                account = issued ?? (OfflineAccountStore.IsCode(account) ? account : store.InstalledCode(name) ?? name);
            }
            if (local?.IsAdministrator == true) account = local.Name;
            if (local == null || OfflineAccountStore.IsCode(account))
            {
                var loggedIn = await Task.Run(() => store.Login(account, password, remember), lifetime.Token);
                if (local == null && administrator.HasLocalVault && OfflineAccountStore.IsCode(account))
                {
                    try { local = await Task.Run(() => administrator.LoginLocal(loggedIn.Name, password), lifetime.Token); }
                    catch (UnauthorizedAccessException) { /* A signed playback account can remain valid independently. */ }
                    catch { loggedIn.Dispose(); throw; }
                }
                if (lifetime.IsCancellationRequested || generation != loginGeneration) { loggedIn.Dispose(); return; }
                CloseLoginClick(sender, e);
                if (local is { IsAdministrator: false } && local.Name == loggedIn.Name) localMember = local;
                StartMember(loggedIn);
                return;
            }
            if (local.IsAdministrator)
            {
                if (remember) store.RememberAdministrator(local.Name);
                RefreshManagedAccounts(local.Id);
            }
            else
            {
                if (remember) store.RememberLocalMember(local.Name);
                localMember = local;
                memberTimer.Start();
            }
            session = new(local.Id, local.IsAdministrator, local.IsProgrammer);
            CloseLoginClick(sender, e);
            UpdateLayoutState();
            Status.Text = local.IsProgrammer ? "程序员已离线登录。" :
                local.IsAdministrator ? "管理员已离线登录。" : $"{local.Name} 已登录本机成员账号。";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (generation == loginGeneration) LoginMessage.Text = error.Message; }
        finally
        {
            if (generation == loginGeneration)
            {
                LoginButton.IsEnabled = SavedAccountRow.IsEnabled = Account.IsEnabled = RememberAccount.IsEnabled = true;
                ImportAccountTextButton.IsEnabled = true;
            }
        }
    }

    private async void OpenClick(object sender, RoutedEventArgs e)
    {
        if (session is null) return;
        var picker = new OpenFileDialog
        {
            Filter = "视频 (*.mp4;*.mkv;*.svideo)|*.mp4;*.mkv;*.svideo|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (picker.ShowDialog(this) != true) return;

        AddPlaylistFiles(picker.FileNames);
        await RequestPlaybackAsync(new PlaylistEntry(picker.FileName));
    }

    private async void LoadFolderClick(object sender, RoutedEventArgs e)
    {
        if (session is null || scanningFolder) return;
        var picker = new OpenFolderDialog { Title = "加载视频文件夹" };
        if (picker.ShowDialog(this) == true) await LoadPlaylistFolderAsync(picker.FolderName);
    }

    private async Task LoadPlaylistFolderAsync(string folder)
    {
        if (session is not { } current || scanningFolder) return;
        scanningFolder = true;
        Status.Text = "正在查找文件夹里的视频…";
        try
        {
            var paths = await Task.Run(() => PlaylistFiles.Scan(folder, lifetime.Token), lifetime.Token);
            if (!ReferenceEquals(session, current) || lifetime.IsCancellationRequested) return;

            var added = AddPlaylistFiles(paths);
            Status.Text = paths.Length == 0 ? "此文件夹及子文件夹中没有支持的视频。" :
                added == 0 ? "这些视频已在播放列表中。" : $"已添加 {added} 个视频。";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(session, current)) Status.Text = $"无法读取文件夹：{error.Message}";
        }
        finally { scanningFolder = false; }
    }

    private async void OpenZipClick(object sender, RoutedEventArgs e)
    {
        if (session is null || scanningFolder) return;
        var picker = new OpenFileDialog { Filter = "ZIP 压缩包 (*.zip)|*.zip", CheckFileExists = true };
        if (picker.ShowDialog(this) == true) await LoadPlaylistZipAsync(picker.FileName);
    }

    private async Task LoadPlaylistZipAsync(string path)
    {
        if (session is not { } current || scanningFolder) return;
        scanningFolder = true;
        Status.Text = "正在读取压缩包目录…";
        try
        {
            var entries = await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                return ZipVideo.List(file, lifetime.Token);
            }, lifetime.Token);
            if (!ReferenceEquals(session, current) || lifetime.IsCancellationRequested) return;

            var added = AddPlaylistEntries(entries.Select(entry => new PlaylistEntry(path, entry)));
            Status.Text = entries.Count == 0 ? "压缩包中没有支持的视频。" :
                added == 0 ? "这些视频已在播放列表中。" : $"已列出 {added} 个视频，双击可播放。";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(session, current)) Status.Text = $"无法打开 ZIP：{error.Message}";
        }
        finally { scanningFolder = false; }
    }

    private int AddPlaylistFiles(IEnumerable<string> paths) =>
        AddPlaylistEntries(paths.Select(path => new PlaylistEntry(Path.GetFullPath(path))));

    private int AddPlaylistEntries(IEnumerable<PlaylistEntry> entries)
    {
        var knownPaths = new HashSet<string>(playlist.Select(Identity), StringComparer.OrdinalIgnoreCase);
        int previousCount = playlist.Count;
        foreach (var entry in entries)
        {
            if (knownPaths.Add(Identity(entry))) playlist.Add(entry);
        }

        int added = playlist.Count - previousCount;
        if (added == 0) return 0;

        var selected = PlaylistList.SelectedItem as PlaylistEntry;
        playlist.Sort(PlaylistFiles.Compare);
        PlaylistList.ItemsSource = playlist.ToArray();
        PlaylistList.SelectedItem = selected ?? playlist[0];
        PlaylistCount.Text = $"共 {playlist.Count} 集";
        UpdateSidePanels();
        return added;
    }

    private static string Identity(PlaylistEntry entry) => $"{entry.FullPath}\0{entry.Archived?.Index}";

    private void PlaylistSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        PlaylistPlayButton.IsEnabled = PlaylistList.SelectedItem is PlaylistEntry;

    private async void PlaylistPlayClick(object sender, RoutedEventArgs e)
    {
        if (PlaylistList.SelectedItem is PlaylistEntry entry) await RequestPlaybackAsync(entry);
    }

    private async void PlaylistDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(PlaylistList, source) is not ListBoxItem { Content: PlaylistEntry entry }) return;
        e.Handled = true;
        await RequestPlaybackAsync(entry);
    }

    private async void PlaylistKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || PlaylistList.SelectedItem is not PlaylistEntry entry) return;
        e.Handled = true;
        if (!e.IsRepeat) await RequestPlaybackAsync(entry);
    }

    private async Task RequestPlaybackAsync(PlaylistEntry entry)
    {
        int request = ++playbackRequest;
        playbackCancellation?.Cancel();
        if (activePlayback is not null) await activePlayback;
        if (request != playbackRequest || session is null || lifetime.IsCancellationRequested) return;

        var started = PlaySequenceAsync(entry, request);
        activePlayback = started;
        try { await started; }
        finally { if (ReferenceEquals(activePlayback, started)) activePlayback = null; }
    }

    private TaskCompletionSource<bool>? nextDecision;

    private void AutoNextOff(object sender, RoutedEventArgs e)
    {
        if (nextDecision is null) return;
        playbackCancellation?.Cancel();
        Status.Text = "已取消连续播放。";
    }
    private void PlayNextNow(object sender, RoutedEventArgs e) => nextDecision?.TrySetResult(true);
    private void IgnoreNextPanelClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private async Task PlaySequenceAsync(PlaylistEntry entry, int request)
    {
        bool automatic = false;
        try
        {
            while (request == playbackRequest && session is not null && !lifetime.IsCancellationRequested)
            {
                var match = playlist.Find(item => StringComparer.OrdinalIgnoreCase.Equals(Identity(item), Identity(entry)));
                if (match is null) break;
                if (!automatic) SelectEntry(match);
                if (!await OpenEntryAsync(match, automatic) || request != playbackRequest ||
                    AutoNext.IsChecked != true || Loop.IsChecked == true) break;
                int index = playlist.IndexOf(match);
                if (index < 0 || index + 1 >= playlist.Count) break;
                entry = playlist[index + 1];
                automatic = true;
            }
        }
        finally
        {
            if (fullscreen && !lifetime.IsCancellationRequested) ToggleFullscreen();
        }
    }

    private void SelectEntry(PlaylistEntry entry)
    {
        PlaylistList.SelectedItem = entry;
        PlaylistList.ScrollIntoView(entry);
    }

    private async Task WaitForNextAsync(PlaylistEntry next, CancellationToken token)
    {
        var decision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        nextDecision = decision;
        NextTitle.Text = next.FileName;
        NextTitle.ToolTip = next.Location;
        NextPanel.Visibility = Visibility.Visible;
        var elapsed = Stopwatch.StartNew();
        for (int seconds = 3; seconds > 0; seconds--)
        {
            CountdownLabel.Text = $"{seconds} 秒后播放下一节";
            var delay = TimeSpan.FromSeconds(4 - seconds) - elapsed.Elapsed;
            if (delay <= TimeSpan.Zero) continue;
            if (await Task.WhenAny(decision.Task, Task.Delay(delay, token)) == decision.Task) break;
            token.ThrowIfCancellationRequested();
        }
        token.ThrowIfCancellationRequested();
        CountdownLabel.Text = "正在加载下一节…";
    }

    private void HideCountdown()
    {
        nextDecision = null;
        NextPanel.Visibility = Visibility.Collapsed;
    }

    private Task OpenVideoAsync(string path) => OpenEntryAsync(new PlaylistEntry(path));

    private async Task<bool> OpenEntryAsync(PlaylistEntry entry, bool automatic = false)
    {
        if (licenses is not { } store || session is not { } current || playbackCancellation is not null) return false;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        playbackCancellation = cancel;
        UpdateLayoutState();
        StopButton.IsEnabled = true;
        FileNameLabel.Text = entry.FileName;
        ResolutionLabel.Visibility = Visibility.Collapsed;
        FileBadge.ToolTip = entry.Location;
        SourceLabel.Text = entry.Archived is null ? "本地视频" : "ZIP 视频";
        Status.Text = automatic ? "正在预加载下一节…" : "正在获取播放许可…";
        var startSignal = automatic ? WaitForNextAsync(entry, cancel.Token) : Task.CompletedTask;
        try
        {
            VerifyPlaybackProtection();
            if (!ffmpegLoaded) { Security.LoadFfmpeg(); ffmpegLoaded = true; }
            using var source = await Task.Run(() => File.OpenRead(entry.FullPath), cancel.Token);
            using var archiveVideo = entry.Archived is { } item
                ? await Task.Run(() => ZipVideo.Open(source, item, cancel.Token), cancel.Token) : null;
            var input = archiveVideo ?? source;
            (VideoHeader? Header, VideoFormat? PlainFormat) ReadFormat()
            {
                var encrypted = VideoHeader.ReadIfEncrypted(input);
                return encrypted is null ? (null, LocalVideo.Detect(input)) : (encrypted, null);
            }
            // The first read of a ZIP entry can decompress a block, even for a short signature.
            var (header, localFormat) = await Task.Run(ReadFormat, cancel.Token);
            if (header is null)
            {
                await PlayStreamAsync(input, localFormat!.Value, entry, startSignal, "正在播放", cancel.Token);
                Status.Text = "播放结束。";
                return !cancel.IsCancellationRequested;
            }
            if (recordingActive)
                throw new InvalidOperationException("请先停止录屏，再播放加密视频。");
            (byte[] Key, DateTimeOffset Expires, string Author)? owned = null;
            if (current.IsAdministrator)
            {
                try
                {
                    var own = await Task.Run(() => administrator.Open(current.Subject, header.MediaId), cancel.Token);
                    owned = (own.Key, DateTimeOffset.MaxValue, own.Author);
                }
                catch (UnauthorizedAccessException) { }
            }
            var (key, expires, _) = owned ?? await OpenMemberVideo(store, header.MediaId, cancel.Token, startSignal);
            EncryptedVideoReader reader;
            try
            {
                cancel.Token.ThrowIfCancellationRequested();
                reader = new EncryptedVideoReader(input, key, header.MediaId);
            }
            finally { CryptographicOperations.ZeroMemory(key); }
            offlinePlayback = true;
            SourceLabel.Text = "加密视频";
            using (reader)
            using (var monitorCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token))
            {
                var monitor = MonitorAsync(expires, cancel, monitorCancellation.Token);
                try
                {
                    await PlayStreamAsync(reader, header.Format, entry, startSignal, "正在离线播放", cancel.Token);
                    Status.Text = "播放结束。";
                }
                finally
                {
                    await monitorCancellation.CancelAsync();
                    string? stopped = await monitor;
                    if (stopped is not null) Status.Text = stopped;
                }
            }
            return !cancel.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            if (automatic)
            {
                cancel.Cancel();
                HideCountdown();
            }
            ClearScreen();
            controlsIdleTimer.Stop();
            playback = null;
            offlinePlayback = false;
            playbackCancellation = null;
            PauseButton.IsEnabled = StopButton.IsEnabled = Progress.IsEnabled = FullscreenButton.IsEnabled = false;
            PauseButton.Content = "暂停";
            UpdateLayoutState();
            PublishProgress(0, 0);
        }
        return false;
    }

    private Task PlayStreamAsync(Stream stream, VideoFormat format, PlaylistEntry entry,
        Task startSignal, string playingStatus, CancellationToken ct)
    {
        var engine = new Playback(Speeds[Speed.SelectedIndex])
        {
            UseGpu = (RenderCapability.Tier >> 16) > 0 && RenderOptions.ProcessRenderMode != RenderMode.SoftwareOnly,
            Looping = Loop.IsChecked == true,
            Volume = muted ? 0 : (float)(Volume.Value / 100)
        };
        bool firstFrame = true;
        void Render(VideoFrame frame, double time, double duration)
        {
            // Only the decoder thread waits. Playback starts its audio clock after this callback.
            if (firstFrame)
            {
                if (!startSignal.IsCompleted)
                    Dispatcher.Invoke(() => Status.Text = "下一节已就绪", DispatcherPriority.Normal, ct);
                startSignal.WaitAsync(ct).GetAwaiter().GetResult();
            }
            Dispatcher.Invoke(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (firstFrame)
                {
                    if (nextDecision is not null)
                    {
                        SelectEntry(entry);
                        HideCountdown();
                    }
                    playback = engine;
                    Status.Text = playingStatus;
                    UpdateLayoutState();
                    RevealPlaybackControls();
                    PauseButton.IsEnabled = FullscreenButton.IsEnabled = true;
                    firstFrame = false;
                }
                Draw(frame, time, duration);
            }, DispatcherPriority.Render, ct);
        }
        return Task.Run(() => engine.Run(stream, format, Render,
            message => Dispatcher.Invoke(() =>
            {
                playingStatus = message;
                Status.Text = message;
            }, DispatcherPriority.Normal, ct), ct), ct);
    }

    private async Task<string?> MonitorAsync(DateTimeOffset expires, CancellationTokenSource playbackStop, CancellationToken ct)
    {
        var start = DateTimeOffset.UtcNow;
        var elapsed = Stopwatch.StartNew();
        try
        {
            while (true)
            {
                VerifyPlaybackProtection();
                if (DateTimeOffset.UtcNow >= expires || elapsed.Elapsed >= expires - start)
                    throw new InvalidOperationException("离线权限已到期，请联系管理员续期。");
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return null; }
        catch (Exception error)
        {
            ClearScreen();
            await playbackStop.CancelAsync();
            return error is OperationCanceledException ? "播放许可证已到期。" : error.Message;
        }
    }

    private void VerifyPlaybackProtection()
    {
        Security.CheckDebugger();
        if (!protectedWindow || !Security.IsWindowProtected(window))
            throw new InvalidOperationException("录屏保护不可用，播放已停止。");
    }

    private unsafe void Draw(VideoFrame frame, double position, double duration)
    {
        if (playbackCancellation?.IsCancellationRequested != false) return;
        VerifyPlaybackProtection();
        if (frame.TextureFrame != null)
        {
            try
            {
                if (gpuSurface?.Matches(frame) != true)
                {
                    ClearScreen();
                    gpuSurface = new GpuVideoSurface(window, frame);
                }
                gpuSurface.Present(frame);
                if (Screen.Source != gpuSurface.Image)
                {
                    Screen.Source = gpuSurface.Image;
                    ShowVideoMode(frame, "GPU 硬解与渲染", gpuSurface.Adapter + " · D3D11VA");
                }
            }
            catch (Exception error) when (error is SharpGen.Runtime.SharpGenException or
                System.Runtime.InteropServices.COMException or ArgumentException or InvalidOperationException or
                NotSupportedException or DllNotFoundException or EntryPointNotFoundException or GpuPlaybackException)
            {
                ClearScreen();
                throw new GpuPlaybackException("显卡渲染不可用：" + error.Message, error);
            }
        }
        else
        {
            if (surface?.PixelWidth != frame.Width || surface.PixelHeight != frame.Height)
            {
                ClearScreen();
                surface = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
                Screen.Source = surface;
                ShowVideoMode(frame, "CPU 软解", playback?.GpuFallback ?? "当前设备或视频格式未启用硬件解码");
            }
            surface.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.Pixels, frame.Width * 4, 0);
        }
        if (!seeking) PublishProgress(position, duration);
    }

    private void ShowVideoMode(VideoFrame frame, string mode, string detail)
    {
        ResolutionLabel.Text = $"{VideoResolution.Describe(frame.Width, frame.Height)} · {mode}";
        ResolutionLabel.ToolTip = detail;
        ResolutionLabel.Visibility = Visibility.Visible;
    }

    private unsafe void ClearScreen()
    {
        if (gpuSurface != null)
        {
            Screen.Source = null;
            gpuSurface.Dispose();
            gpuSurface = null;
        }
        if (surface is null) return;
        surface.Lock();
        try
        {
            new Span<byte>((void*)surface.BackBuffer, surface.BackBufferStride * surface.PixelHeight).Clear();
            surface.AddDirtyRect(new Int32Rect(0, 0, surface.PixelWidth, surface.PixelHeight));
        }
        finally { surface.Unlock(); }
        Screen.Source = null;
        surface = null;
    }

    private void PublishProgress(double position, double duration)
    {
        updating = true;
        Progress.Maximum = duration > 0 ? duration : Math.Max(1, position);
        Progress.Value = Math.Clamp(position, 0, Progress.Maximum);
        Progress.IsEnabled = duration > 0 && playback is not null;
        Time.Text = FormatTime(position) + " / " + FormatTime(duration);
        updating = false;
    }

    private static string FormatTime(double seconds) =>
        TimeSpan.FromSeconds(Math.Clamp(seconds, 0, TimeSpan.MaxValue.TotalSeconds - 1))
            .ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"mm\:ss");

    private void SeekStart(object sender, MouseButtonEventArgs e) => seeking = true;
    private void SeekEnd(object sender, MouseButtonEventArgs e)
    {
        if (seeking) playback?.Seek(Progress.Value);
        seeking = false;
        RevealPlaybackControls();
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updating) return;
        if (seeking) Time.Text = FormatTime(e.NewValue) + " / " + FormatTime(Progress.Maximum);
        else playback?.Seek(e.NewValue);
    }

    private void LoopChanged(object sender, RoutedEventArgs e)
    {
        if (playback is { } engine) engine.Looping = Loop.IsChecked == true;
    }

    private void PauseClick(object sender, RoutedEventArgs e)
    {
        if (playback is not { } engine) return;
        engine.Paused = !engine.Paused;
        PauseButton.Content = engine.Paused ? "继续" : "暂停";
        Status.Text = engine.Paused ? "播放已暂停" : offlinePlayback ? "正在离线播放" : "正在播放";
        RevealPlaybackControls();
    }

    private void StopClick(object sender, RoutedEventArgs e)
    {
        playbackCancellation?.Cancel();
        ClearScreen();
        playbackRequest++;
        Status.Text = "播放已停止。";
    }

    private void PlayerCardSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var card = (Border)sender;
        card.Clip = new RectangleGeometry(new Rect(e.NewSize), 6, 6);
    }

    private void OnPlaybackPointerActivity(object sender, MouseEventArgs e) => RevealPlaybackControls();

    private void RevealPlaybackControls()
    {
        controlsIdleTimer.Stop();
        if (playback is not { } engine) return;
        PlaybackControls.Visibility = Visibility.Visible;
        if (!engine.Paused) controlsIdleTimer.Start();
    }

    private void OnPlaybackControlsIdle(object? sender, EventArgs e)
    {
        if (playback is not { Paused: false })
        {
            controlsIdleTimer.Stop();
            return;
        }

        if (PlaybackControls.IsMouseCaptureWithin || Speed.IsDropDownOpen) return;
        controlsIdleTimer.Stop();
        PlaybackControls.Visibility = Visibility.Collapsed;
    }

    private void SpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (playback is { } engine && Speed.SelectedIndex >= 0)
            engine.Rate = Speeds[Speed.SelectedIndex];
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdateVolume();

    private void MuteClick(object sender, RoutedEventArgs e)
    {
        muted = !muted;
        UpdateVolume();
    }

    private void UpdateVolume()
    {
        if (Volume is null || MuteButton is null) return;
        if (playback is { } engine) engine.Volume = muted ? 0 : (float)(Volume.Value / 100);
        MuteButton.Content = muted ? "取消静音" : "静音";
        Volume.ToolTip = $"音量 {Volume.Value:0}%（↑ / ↓）";
    }

    private void FullscreenClick(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void VideoClick(object sender, MouseButtonEventArgs e)
    {
        if (playback is null || e.ClickCount != 2) return;
        ToggleFullscreen();
        e.Handled = true;
    }

    private void ToggleFullscreen()
    {
        if (fullscreen)
        {
            WindowState = WindowState.Normal;
            ResizeMode = previousResizeMode;
            WindowStyle = previousWindowStyle;
            WindowChrome.SetWindowChrome(this, previousWindowChrome);
            WindowState = previousWindowState;
            Workspace.SetResourceReference(MarginProperty, "WorkspaceMargin");
            Header.Visibility = Visibility.Visible;
            FullscreenButton.Content = "全屏";
        }
        else
        {
            previousWindowState = WindowState;
            previousWindowStyle = WindowStyle;
            previousWindowChrome = WindowChrome.GetWindowChrome(this);
            previousResizeMode = ResizeMode;
            WindowState = WindowState.Normal;
            WindowChrome.SetWindowChrome(this, null);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            Workspace.Margin = new Thickness(0);
            Header.Visibility = Visibility.Collapsed;
            FullscreenButton.Content = "退出全屏";
        }
        fullscreen = !fullscreen;
        UpdateLayoutState();
        RevealPlaybackControls();
    }

    private static BitmapImage Asset(string name) =>
        new(new Uri($"pack://application:,,,/Player;component/Assets/{name}.png"));

    private void UpdateLayoutState()
    {
        bool loggedIn = session is not null;
        bool isAdmin = session?.IsAdministrator == true;
        bool openingOrPlaying = playbackCancellation is not null;
        LoginPanel.Visibility = loggedIn ? Visibility.Collapsed : Visibility.Visible;
        bool signedIn = isAdmin || member != null || localMember != null;
        ShowLoginButton.Visibility = signedIn || openingOrPlaying ? Visibility.Collapsed : Visibility.Visible;
        RoleBadge.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        LogoutButton.Content = signedIn ? "退出登录" : "返回首页";
        LogoutButton.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        PlaybackControls.Visibility = playback is not null ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(PlaybackControls, playback is null ? 1 : 0);
        RoleName.Text = session?.IsProgrammer == true ? "程序员" : isAdmin ? "管理员" : member?.Remaining ?? "普通成员";
        RoleName.ToolTip = member?.Name ?? localMember?.Name;
        CreateAdministratorOption.Visibility = session?.IsProgrammer == true ? Visibility.Visible : Visibility.Collapsed;
        ImportToolbarButton.Visibility = loggedIn && !fullscreen ? Visibility.Visible : Visibility.Collapsed;
        PasswordToolbarButton.Visibility = loggedIn && !isAdmin && !fullscreen ? Visibility.Visible : Visibility.Collapsed;
        PhoneAccountButton.Visibility = (member != null || localMember != null) && !fullscreen ? Visibility.Visible : Visibility.Collapsed;
        PlaylistActions.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        RecordButton.Visibility = loggedIn ? Visibility.Visible : Visibility.Collapsed;
        UpdateSidePanels();
        StatusIcon.Source = Asset(loggedIn ? "offline" : "info");
        VideoPrompt.Visibility = openingOrPlaying ? Visibility.Collapsed : Visibility.Visible;
        if (!openingOrPlaying)
        {
            FileNameLabel.Text = loggedIn ? "我的视频" : "加密视频播放器";
            FileBadge.ToolTip = null;
            SourceLabel.Text = loggedIn ? "本地播放   /   离线授权" : "离线播放";
            ResolutionLabel.Visibility = Visibility.Collapsed;
        }
        EmptyHint.Text = loggedIn ? "选择要播放的视频" : "离线视频播放器";
        FormatHint.Text = loggedIn ? "支持 MP4、MKV 和 .svideo" : "支持本地 MP4、MKV 和加密 .svideo 文件";
        OpenButton.IsEnabled = loggedIn;
        // Keep the central action as the primary idle affordance.
        PromptOpen.Visibility = loggedIn && !openingOrPlaying ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.Visibility = openingOrPlaying ? Visibility.Visible : Visibility.Collapsed;
        Footer.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MinimizeWindowClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeWindowClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CloseWindowClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (MaximizeWindowButton is null) return;
        bool maximized = WindowState == WindowState.Maximized;
        string action = maximized ? "还原窗口" : "最大化";
        MaximizeWindowButton.ToolTip = action;
        AutomationProperties.SetName(MaximizeWindowButton, action);
        MaximizeWindowGlyph.Data = Geometry.Parse(maximized
            ? "M 3,3 V 0 H 11 V 8 H 8 M 0,3 H 8 V 11 H 0 Z"
            : "M 0,0 H 10 V 10 H 0 Z");
    }

    private void ToggleSidePanelClick(object sender, RoutedEventArgs e)
    {
        sidePanelCollapsed = !sidePanelCollapsed;
        UpdateSidePanels();
    }

    private void UpdateSidePanels()
    {
        bool showAdmin = session?.IsAdministrator == true && !fullscreen;
        bool showPlaylist = session is not null && playlist.Count > 0 && !fullscreen;
        bool hasTools = showAdmin || showPlaylist;
        bool showTools = hasTools && !sidePanelCollapsed;
        SidePanelButton.Visibility = hasTools ? Visibility.Visible : Visibility.Collapsed;
        SidePanelButton.Content = sidePanelCollapsed ? "展开侧栏" : "收起侧栏";
        SidePanelButton.ToolTip = sidePanelCollapsed ? "展开右侧功能栏" : "收起右侧功能栏";
        if (SidePanels.Visibility == Visibility.Visible) toolsWidth = ToolsColumn.Width.Value;
        SidePanels.Visibility = PanelSplitter.Visibility = showTools ? Visibility.Visible : Visibility.Collapsed;
        ToolsColumn.MinWidth = showTools ? 310 : 0;
        ToolsColumn.Width = showTools ? new GridLength(toolsWidth) : GridLength.Auto;
        UpdateToolsLimit();
        AdminPanel.Visibility = showAdmin ? Visibility.Visible : Visibility.Collapsed;
        PlaylistPanel.Visibility = showPlaylist ? Visibility.Visible : Visibility.Collapsed;
        PlaylistRow.Height = showPlaylist ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        AdminRow.Height = showAdmin ? new GridLength(1.35, GridUnitType.Star) : new GridLength(0);
        if (showAdmin && showPlaylist)
            AdminPanel.SetResourceReference(MarginProperty, "StackedPanelMargin");
        else
            AdminPanel.ClearValue(MarginProperty);
    }

    private void PanelResized(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) =>
        toolsWidth = ToolsColumn.Width.Value;

    private void WorkspaceSizeChanged(object sender, SizeChangedEventArgs e) => UpdateToolsLimit();

    private void UpdateToolsLimit() =>
        ToolsColumn.MaxWidth = SidePanels.Visibility == Visibility.Visible
            ? Math.Max(310, Workspace.ActualWidth - PanelSplitter.Width - 400)
            : double.PositiveInfinity;

    private void OnPlaybackKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (RecordingOverlay.IsVisible)
        {
            if (key == Key.Escape) { CloseRecordingDrawer(); e.Handled = true; }
            return;
        }
        if (GrantOverlay.IsVisible)
        {
            if (key == Key.Escape) { CloseGrant(); e.Handled = true; }
            return;
        }
        if (LoginOverlay.Visibility == Visibility.Visible)
        {
            if (key == Key.Escape)
            {
                CloseLoginClick(sender, e);
                e.Handled = true;
            }
            return;
        }
        var modifiers = Keyboard.Modifiers;
        if (nextDecision is not null && modifiers == ModifierKeys.None && key is Key.S or Key.Escape &&
            Keyboard.FocusedElement is not (TextBox or PasswordBox))
        {
            StopClick(sender, e);
            e.Handled = true;
            return;
        }
        if (modifiers == ModifierKeys.Control && key == Key.O && OpenButton.IsEnabled)
        {
            OpenClick(sender, e);
            e.Handled = true;
            return;
        }

        if (modifiers != ModifierKeys.None || playback is null || Speed.IsDropDownOpen ||
            Keyboard.FocusedElement is TextBox or PasswordBox) return;
        if ((PlaylistList.IsKeyboardFocusWithin || PanelSplitter.IsKeyboardFocusWithin) &&
            key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home) return;
        switch (key)
        {
            case Key.Space:
            case Key.K:
                if (!e.IsRepeat) PauseClick(sender, e);
                break;
            case Key.Left when Progress.IsEnabled:
                Progress.Value -= 5;
                break;
            case Key.Right when Progress.IsEnabled:
                Progress.Value += 5;
                break;
            case Key.Home when Progress.IsEnabled:
                Progress.Value = 0;
                break;
            case Key.Up:
            case Key.Down:
                muted = false;
                Volume.Value += key == Key.Up ? 5 : -5;
                UpdateVolume();
                break;
            case Key.M:
                if (!e.IsRepeat) MuteClick(sender, e);
                break;
            case Key.F:
            case Key.F11:
            case Key.Escape when fullscreen:
                if (!e.IsRepeat) ToggleFullscreen();
                break;
            case Key.OemOpenBrackets:
            case Key.OemCloseBrackets:
                Speed.SelectedIndex = Math.Clamp(Speed.SelectedIndex + (key == Key.OemOpenBrackets ? -1 : 1),
                    0, Speeds.Length - 1);
                break;
            case Key.R:
                Speed.SelectedIndex = Array.IndexOf(Speeds, 1);
                break;
            case Key.S:
                if (!e.IsRepeat) StopClick(sender, e);
                break;
            default:
                return;
        }
        RevealPlaybackControls();
        e.Handled = true;
    }

    private async void EncryptClick(object sender, RoutedEventArgs e)
    {
        if (session?.IsAdministrator != true) return;
        var source = new OpenFileDialog
        {
            Title = "选择要加密的视频（可多选）",
            Filter = "本地视频 (*.mp4;*.mkv)|*.mp4;*.mkv",
            Multiselect = true
        };
        if (source.ShowDialog(this) != true) return;
        if (source.FileNames.Length == 1)
        {
            await EncryptVideoAsync(source.FileName);
            return;
        }

        string folder = outputFolder ?? DefaultOutputFolder();
        await RunVideoBatchAsync(source.FileNames, "加密", folder,
            (admin, path, ct) => EncryptFileAsync(admin, path, folder, ct));
    }

    private static string DefaultOutputFolder()
    {
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify);
        return string.IsNullOrWhiteSpace(folder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Videos")
            : folder;
    }

    private void UpdateOutputFolderLabel()
    {
        OutputFolderLabel.Text = outputFolder ?? DefaultOutputFolder();
        OutputFolderLabel.ToolTip = OutputFolderLabel.Text;
    }

    private void ChooseOutputFolderClick(object sender, RoutedEventArgs e)
    {
        if (session?.IsAdministrator != true) return;
        var path = outputFolder ?? DefaultOutputFolder();
        var picker = new OpenFolderDialog { Title = "选择加密视频输出文件夹" };
        if (Directory.Exists(path)) picker.InitialDirectory = path;
        if (picker.ShowDialog(this) != true) return;
        outputFolder = picker.FolderName;
        UpdateOutputFolderLabel();
    }

    private void ResetOutputFolderClick(object sender, RoutedEventArgs e)
    {
        outputFolder = null;
        UpdateOutputFolderLabel();
    }

    private Task EncryptVideoAsync(string sourcePath) => RunAdminAsync(async (admin, ct) =>
    {
        string destination = await EncryptFileAsync(admin, sourcePath, outputFolder ?? DefaultOutputFolder(), ct);
        return $"加密文件已保存：{destination}";
    });

    private Task<string> EncryptFileAsync(Guid admin, string source, string folder, CancellationToken ct) =>
        Task.Run(() =>
        {
            Directory.CreateDirectory(folder);
            string destination = Path.Combine(folder, Path.ChangeExtension(Path.GetFileName(source), ".svideo"));
            EnsureDestinationAvailable(destination);

            var id = Guid.NewGuid();
            var key = administrator.CreateVideoKey(admin, id);
            string staging = destination + "." + id.ToString("N") + ".partial";
            try
            {
                using (var input = File.OpenRead(source))
                using (var output = new FileStream(staging, FileMode.CreateNew))
                {
                    var format = LocalVideo.Detect(input, source);
                    EncryptedVideoWriter.Write(input, output, id, format, key, ct);
                    output.Flush(flushToDisk: true);
                }
                ct.ThrowIfCancellationRequested();
                administrator.CommitVideo(admin, id, key, staging, destination);
                return destination;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                File.Delete(staging);
            }
        }, ct);

    private async void ExportClick(object sender, RoutedEventArgs e)
    {
        if (session?.IsAdministrator != true) return;
        var source = new OpenFileDialog
        {
            Title = "选择要解密的视频（可多选）",
            Filter = "加密视频 (*.svideo)|*.svideo",
            Multiselect = true
        };
        if (source.ShowDialog(this) != true) return;
        if (source.FileNames.Length == 1)
        {
            await RunAdminAsync(async (admin, ct) =>
            {
                string? destination = await ExportFileAsync(admin, source.FileName, null, ct);
                return destination is null ? "已取消导出。" : $"明文视频已导出：{destination}";
            });
            return;
        }

        var folder = new OpenFolderDialog { Title = "选择解密视频保存文件夹" };
        if (Directory.Exists(DefaultOutputFolder())) folder.InitialDirectory = DefaultOutputFolder();
        if (folder.ShowDialog(this) != true) return;
        await RunVideoBatchAsync(source.FileNames, "解密", folder.FolderName,
            (admin, path, ct) => ExportFileAsync(admin, path, folder.FolderName, ct));
    }

    private async Task<string?> ExportFileAsync(Guid admin, string source, string? batchFolder, CancellationToken ct)
    {
        using var input = await Task.Run(() => File.OpenRead(source), ct);
        ct.ThrowIfCancellationRequested();
        var header = await Task.Run(() => VideoHeader.Read(input), ct);
        ct.ThrowIfCancellationRequested();
        string extension = header.Format == VideoFormat.Mp4 ? ".mp4" : ".mkv";
        string destination;
        if (batchFolder is null)
        {
            var picker = new SaveFileDialog
            {
                Filter = $"明文视频 (*{extension})|*{extension}", DefaultExt = extension,
                FileName = Path.GetFileNameWithoutExtension(source)
            };
            if (picker.ShowDialog(this) != true) return null;
            destination = picker.FileName;
            if (!Path.GetExtension(destination).Equals(extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"此视频应导出为 {extension}。");
        }
        else
        {
            destination = Path.Combine(batchFolder, Path.GetFileNameWithoutExtension(source) + extension);
            EnsureDestinationAvailable(destination);
        }

        await Task.Run(() =>
        {
            string staging = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
            var buffer = new byte[VideoHeader.DefaultBlockSize];
            var (key, _) = administrator.Open(admin, header.MediaId);
            try
            {
                using var reader = new EncryptedVideoReader(input, key, header.MediaId);
                using (var output = new FileStream(staging, FileMode.CreateNew))
                {
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        int count = reader.Read(buffer);
                        if (count == 0) break;
                        output.Write(buffer, 0, count);
                    }
                    output.Flush(flushToDisk: true);
                }
                ct.ThrowIfCancellationRequested();
                File.Move(staging, destination, overwrite: batchFolder is null);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
                CryptographicOperations.ZeroMemory(buffer);
                File.Delete(staging);
            }
        }, ct);
        return destination;
    }

    private static void EnsureDestinationAvailable(string destination)
    {
        if (File.Exists(destination))
            throw new IOException($"输出文件已存在：{destination}。请选择其他输出文件夹，或移走同名文件。");
    }

    private Task RunVideoBatchAsync(string[] files, string action, string folder,
        Func<Guid, string, CancellationToken, Task> process) => RunAdminAsync(async (admin, ct) =>
    {
        int successful = 0;
        var failures = new List<string>();
        for (int index = 0; index < files.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            string path = files[index];
            string name = Path.GetFileName(path);
            Status.Text = $"正在{action} {index + 1}/{files.Length} · {name}";
            try
            {
                await process(admin, path, ct);
                successful++;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                UnauthorizedAccessException or CryptographicException or NotSupportedException)
            {
                failures.Add($"{name} · {error.Message}");
            }
        }

        string summary = $"批量{action}完成，成功 {successful} 个，未完成 {failures.Count} 个。";
        if (failures.Count != 0)
            summary += Environment.NewLine + string.Join(Environment.NewLine, failures);
        return summary + Environment.NewLine + $"输出文件夹：{folder}";
    });

    private void RefreshManagedAccounts(Guid actor)
    {
        var selected = (ManagedAccounts.SelectedItem as OfflineAdministrator.ManagedAccount)?.Account;
        var accounts = administrator.Accounts(actor);
        ManagedAccounts.ItemsSource = accounts;
        ManagedAccounts.SelectedItem = accounts.FirstOrDefault(account => account.Account == selected) ??
            accounts.FirstOrDefault(account => !account.IsAdministrator && account.Enabled);
    }

    private async void CreateAccountClick(object sender, RoutedEventArgs e)
    {
        var password = NewPassword.Password;
        NewPassword.Clear();
        var account = NewAccount.Text;
        var asAdmin = session?.IsProgrammer == true && CreateAdministratorOption.IsChecked == true;
        await RunAdminAsync(async (actor, ct) =>
        {
            await Task.Run(() => administrator.Create(actor, account, password, asAdmin), ct);
            RefreshManagedAccounts(actor);
            ManagedAccounts.SelectedItem = ManagedAccounts.Items.Cast<OfflineAdministrator.ManagedAccount>()
                .FirstOrDefault(user => user.Account == Protocol.Account(account));
            NewAccount.Clear();
            return asAdmin ? "管理员已创建。" : "普通成员已创建。";
        });
    }

    private async void ToggleAccountClick(object sender, RoutedEventArgs e)
    {
        AccountBubble.IsOpen = false;
        if (ManagedAccounts.SelectedItem is not OfflineAdministrator.ManagedAccount target) return;
        await RunAdminAsync(async (actor, ct) =>
        {
            await Task.Run(() => administrator.SetEnabled(actor, target.Account, !target.Enabled), ct);
            RefreshManagedAccounts(actor);
            return target.Enabled ? "账号已停用，已发出的离线权限仍然有效。" : "账号已启用。";
        });
    }

    private async Task RunAdminAsync(Func<Guid, CancellationToken, Task<string>> action)
    {
        if (session is not { IsAdministrator: true } admin ||
            adminCancellation is not null) return;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        adminCancellation = cancel;
        AdminPanel.IsEnabled = false;
        Status.Text = "正在处理…";
        try
        {
            var message = await action(admin.Subject, cancel.Token);
            if (!cancel.IsCancellationRequested) Status.Text = message;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!cancel.IsCancellationRequested)
            {
                Status.Text = error.Message;
                if (GrantOverlay.IsVisible) GrantFeedback.Text = error.Message;
            }
        }
        finally
        {
            adminCancellation = null;
            AdminPanel.IsEnabled = true;
        }
    }

    private void LogoutClick(object sender, RoutedEventArgs e)
    {
        bool signedIn = session?.IsAdministrator == true || member != null || localMember != null;
        memberTimer.Stop();
        member?.Dispose();
        member = null;
        localMember = null;
        recordingStop?.Cancel();
        playbackCancellation?.Cancel();
        ClearScreen();
        session = null;
        playbackRequest++;
        playlist.Clear();
        sidePanelCollapsed = false;
        PlaylistList.ItemsSource = null;
        adminCancellation?.Cancel();
        AdminPanel.Visibility = Visibility.Collapsed;
        ManagedAccounts.ItemsSource = null;
        NewAccount.Clear();
        NewPassword.Clear();
        CreateAdministratorOption.IsChecked = false;
        OpenButton.IsEnabled = false;
        LogoutButton.Visibility = Visibility.Collapsed;
        UpdateLayoutState();
        ShowLoginButton.Focus();
        Status.Text = signedIn ? "已退出登录。" : "已返回首页，本机授权仍保留。";
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        controlsIdleTimer.Stop();
        lifetime.Cancel();
        memberTimer.Stop();
        member?.Dispose();
        ClearScreen();
    }
}
