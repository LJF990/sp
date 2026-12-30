using System.Security.Cryptography;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Widget;
using Uri = Android.Net.Uri;
using OperationCanceledException = System.OperationCanceledException;
using Orientation = Android.Widget.Orientation;
using Path = System.IO.Path;

namespace SecureVideo.Mobile;

[Activity(Label = "加密视频播放器", MainLauncher = true, Exported = true, Icon = "@mipmap/app_icon",
    Theme = "@android:style/Theme.Material.Light.NoActionBar", ConfigurationChanges =
        Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize |
        Android.Content.PM.ConfigChanges.ScreenLayout | Android.Content.PM.ConfigChanges.SmallestScreenSize)]
public sealed partial class MainActivity : Activity
{
    private const int PickMedia = 10;
    private const int PickConfig = 11;
    private const int SaveDevice = 12;
    private const int PickAccountText = 13;
    private readonly List<MediaItem> items = [];
    private readonly Handler dispatcher = new(Looper.MainLooper!);
    private readonly CancellationTokenSource lifetime = new();
    private OfflineLicenseStore? licenses;
    private AlertDialog? passwordDialog;
    private Func<Uri, Task>? importAccountText;
    private bool pickingAccountText;
    private OfflineMember? member;

    private sealed record MediaItem(Uri Uri, string Document, ZipVideoEntry? Archived)
    {
        public string Name => Archived is null ? Document : Archived.Name;
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.Secure);
        BuildInterface();

        try
        {
            using var embedded = typeof(MainActivity).Assembly.GetManifestResourceStream("SecureVideo.OfflineIssuer");
            using var reader = embedded is null ? null : new StreamReader(embedded);
            licenses = new OfflineLicenseStore(Path.Combine(FilesDir!.AbsolutePath, "offline-licenses"),
                reader?.ReadToEnd() ?? "", OpenOfflineDevice);
            if (licenses.RestoreLast() is { } saved)
                SetStatus($"已自动加载 {saved.Member} 的授权，{saved.Videos.Count} 部视频，{OfflineTerm.Describe(saved.Expires)}。");
        }
        catch (Exception error) { SetStatus(error.Message); }
        UpdateVideoList();
        UpdateProgress();
    }

    private void Browse(int request)
    {
        using var picker = new Intent(Intent.ActionOpenDocument);
        picker.AddCategory(Intent.CategoryOpenable);
        picker.SetType("*/*");
        LaunchPicker(picker, request);
    }

    private RSA OpenOfflineDevice() => MobileAuthorization.OpenDevice(FilesDir!.AbsolutePath, "offline-v1");

    private EditText AddPasswordField(LinearLayout panel, string hint)
    {
        var field = new EditText(this)
        {
            Hint = hint,
            InputType = InputTypes.ClassText | InputTypes.TextVariationPassword
        };
        field.SetSingleLine(true);
        field.SetFilters([new InputFilterLengthFilter(Protocol.MaximumPasswordLength)]);
        panel.AddView(field);
        return field;
    }

    private LinearLayout PasswordForm()
    {
        var panel = new LinearLayout(this) { Orientation = Orientation.Vertical };
        panel.SetPadding(Dp(24), 0, Dp(24), 0);
        return panel;
    }

    private void AccountLogin()
    {
        if (passwordDialog != null) return;
        if (licenses is not { } store)
        {
            Toast.MakeText(this, "离线授权不可用，请检查安装包。", ToastLength.Long)?.Show();
            return;
        }
        StopPlayback();
        if (member != null)
        {
            member.Dispose();
            member = null;
            accountButton.Text = "登录";
            SetStatus("已退出离线账号。");
            return;
        }

        var choices = new List<RememberedAccount>();
        string warning = "";
        try { choices.AddRange(store.Accounts.GetRememberedAccounts().Where(account => OfflineAccountStore.IsCode(account.Account))); }
        catch (Exception failure) { warning = "无法读取已记住的账号：" + failure.Message; }
        choices.Add(new("使用其他账号", ""));
        var panel = PasswordForm();
        var dropdown = new Spinner(this) { ContentDescription = "已记住的账号" };
        void UpdateAccountList()
        {
            var adapter = new ArrayAdapter<string>(this, Android.Resource.Layout.SimpleSpinnerItem,
                choices.Select(account => account.Label).ToArray());
            adapter.SetDropDownViewResource(Android.Resource.Layout.SimpleSpinnerDropDownItem);
            dropdown.Adapter = adapter;
            dropdown.Visibility = choices.Count > 1 ? ViewStates.Visible : ViewStates.Gone;
        }
        UpdateAccountList();
        panel.AddView(dropdown);
        var forget = new Button(this) { Text = "移除记录" };
        panel.AddView(forget);
        var hint = new TextView(this) { Text = "首次登录请导入电脑导出的 TXT，或粘贴完整离线账号。" };
        panel.AddView(hint);
        var account = new EditText(this) { Hint = "账号名或完整离线账号", InputType = InputTypes.ClassText | InputTypes.TextFlagNoSuggestions };
        account.SetSingleLine(true);
        account.SetFilters([new InputFilterLengthFilter(OfflineAccountStore.MaxLength)]);
        panel.AddView(account);
        var import = new Button(this) { Text = "导入账号 TXT" };
        panel.AddView(import);
        var password = AddPasswordField(panel, "成员密码");
        var remember = new CheckBox(this) { Text = "记住账号，下次只需输入密码", Checked = true };
        panel.AddView(remember);
        var error = new TextView(this) { Text = warning };
        error.SetTextColor(Color.Rgb(174, 28, 54));
        panel.AddView(error);
        void ShowAccountSelection(int position)
        {
            var enteringAccount = choices[position].Account.Length == 0;
            hint.Visibility = account.Visibility = import.Visibility = enteringAccount ? ViewStates.Visible : ViewStates.Gone;
            forget.Visibility = enteringAccount ? ViewStates.Gone : ViewStates.Visible;
            remember.Checked = true;
            password.Text = account.Text = "";
            if (enteringAccount) account.RequestFocus();
            else password.RequestFocus();
        }
        ShowAccountSelection(0);
        dropdown.ItemSelected += (_, e) =>
        {
            if (e.Position >= 0 && e.Position < choices.Count) ShowAccountSelection(e.Position);
        };
        forget.Click += (_, _) =>
        {
            int index = dropdown.SelectedItemPosition;
            if (index < 0 || index >= choices.Count - 1) return;
            try
            {
                store.Accounts.HideRememberedAccount(choices[index].Name);
                choices.RemoveAt(index);
                UpdateAccountList();
                dropdown.SetSelection(choices.Count - 1);
                ShowAccountSelection(choices.Count - 1);
                error.Text = "已移除下拉记录，可以手动输入账号和密码。";
            }
            catch (Exception failure) { error.Text = failure.Message; }
        };
        var scroll = new ScrollView(this);
        scroll.AddView(panel);
        var dialog = new AlertDialog.Builder(this).SetTitle("离线账号登录")!.SetView(scroll)!
            .SetNegativeButton("取消", (_, _) => { })!.SetPositiveButton("登录", (_, _) => { })!.Create()!;
        passwordDialog = dialog;
        dialog.DismissEvent += (_, _) =>
        {
            if (ReferenceEquals(passwordDialog, dialog))
            {
                passwordDialog = null;
                importAccountText = null;
            }
            password.Text = account.Text = "";
        };
        dialog.Show();
        dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        var login = dialog.GetButton((int)DialogButtonType.Positive)!;
        var cancel = dialog.GetButton((int)DialogButtonType.Negative)!;
        import.Click += (_, _) =>
        {
            using var picker = new Intent(Intent.ActionOpenDocument);
            picker.AddCategory(Intent.CategoryOpenable);
            picker.SetType("*/*");
            try
            {
                pickingAccountText = true;
                password.Text = "";
                StartActivityForResult(picker, PickAccountText);
            }
            catch (ActivityNotFoundException)
            {
                pickingAccountText = false;
                error.Text = "这台设备没有可用的文件选择器。";
            }
        };
        importAccountText = async uri =>
        {
            login.Enabled = import.Enabled = dropdown.Enabled = account.Enabled = false;
            try
            {
                var code = await Task.Run(() =>
                {
                    if (!DisplayName(uri).EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("请选择电脑导出的账号 TXT 文件。");
                    using var input = ContentResolver!.OpenInputStream(uri) ?? throw new IOException("无法打开账号文本。");
                    return OfflineAccountStore.ReadTextCode(input);
                }, lifetime.Token);
                if (!ReferenceEquals(passwordDialog, dialog) || lifetime.IsCancellationRequested) return;
                account.Text = code;
                error.Text = "账号已填入，请输入账号密码。";
                password.RequestFocus();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (Exception failure)
            {
                if (ReferenceEquals(passwordDialog, dialog)) error.Text = failure.Message;
            }
            finally
            {
                if (ReferenceEquals(passwordDialog, dialog))
                    login.Enabled = import.Enabled = dropdown.Enabled = account.Enabled = true;
            }
        };
        login.Click += async (_, _) =>
        {
            login.Enabled = cancel.Enabled = false;
            dialog.SetCancelable(false);
            int index = Math.Max(0, dropdown.SelectedItemPosition);
            string selected = choices[index].Account;
            bool existing = selected.Length > 0;
            string code = existing ? selected : account.Text ?? "";
            string secret = password.Text ?? "";
            bool save = remember.Checked;
            password.Text = "";
            dropdown.Enabled = account.Enabled = import.Enabled = password.Enabled = remember.Enabled = forget.Enabled = false;
            try
            {
                var result = await Task.Run(() => store.Accounts.Login(code, secret, save));
                if (lifetime.IsCancellationRequested) { result.Dispose(); return; }
                member = result;
                accountButton.Text = "账号";
                SetStatus($"{result.Name} · {result.Remaining}");
                dialog.Dismiss();
            }
            catch (Exception failure)
            {
                if (!dialog.IsShowing) return;
                error.Text = failure.Message;
                login.Enabled = cancel.Enabled = true;
                dropdown.Enabled = account.Enabled = import.Enabled = password.Enabled = remember.Enabled = forget.Enabled = true;
                dialog.SetCancelable(true);
                password.RequestFocus();
            }
        };
    }

    private void ChangePlaybackPassword()
    {
        if (licenses is not { } store || passwordDialog is not null) return;
        StopPlayback();
        var settings = store.PlaybackPassword;
        var panel = PasswordForm();
        panel.AddView(new TextView(this) { Text = "密码仅在本设备生效。设置后，播放已授权的加密视频时需输入密码。" });
        var current = settings.IsConfigured ? AddPasswordField(panel, "旧密码") : null;
        var next = AddPasswordField(panel, "新密码（至少 3 位）");
        var confirm = AddPasswordField(panel, "确认新密码");
        var error = new TextView(this);
        error.SetTextColor(Color.Rgb(174, 28, 54));
        panel.AddView(error);
        var dialog = new AlertDialog.Builder(this).SetTitle("修改本机播放密码")!.SetView(panel)!
            .SetNegativeButton("取消", (_, _) => { })!.SetPositiveButton("保存", (_, _) => { })!.Create()!;
        passwordDialog = dialog;
        dialog.DismissEvent += (_, _) =>
        {
            if (ReferenceEquals(passwordDialog, dialog)) passwordDialog = null;
            if (current is not null) current.Text = "";
            next.Text = confirm.Text = "";
        };
        dialog.Show();
        dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        var save = dialog.GetButton((int)DialogButtonType.Positive)!;
        save.Click += async (_, _) =>
        {
            save.Enabled = false;
            string? old = current?.Text;
            string replacement = next.Text ?? "", confirmation = confirm.Text ?? "";
            try
            {
                await Task.Run(() => settings.Change(old, replacement, confirmation));
                if (!lifetime.IsCancellationRequested) status.Text = "本机播放密码已保存。";
                if (dialog.IsShowing) dialog.Dismiss();
            }
            catch (Exception failure)
            {
                if (dialog.IsShowing) error.Text = failure.Message;
            }
            finally { if (dialog.IsShowing) save.Enabled = true; }
        };
    }

    private Task<string?> AskPlaybackPassword()
    {
        var result = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = PasswordForm();
        var field = AddPasswordField(panel, "本机播放密码");
        var dialog = new AlertDialog.Builder(this).SetTitle("解锁加密视频")!.SetView(panel)!
            .SetNegativeButton("取消", (_, _) => { })!
            .SetPositiveButton("解锁", (_, _) => result.TrySetResult(field.Text ?? ""))!.Create()!;
        passwordDialog = dialog;
        dialog.DismissEvent += (_, _) =>
        {
            field.Text = "";
            if (ReferenceEquals(passwordDialog, dialog)) passwordDialog = null;
            result.TrySetResult(null);
        };
        dialog.Show();
        dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        return result.Task;
    }

    private async Task<(byte[] Key, DateTimeOffset Expires, string Author)> OpenMemberVideo(
        OfflineLicenseStore store, Guid video, CancellationToken token)
    {
        var account = member;
        try { return await Task.Run(() => store.Open(video, member: account), token); }
        catch (PlaybackPasswordRequiredException)
        {
            token.ThrowIfCancellationRequested();
            string password = await AskPlaybackPassword() ?? throw new OperationCanceledException("已取消解锁。");
            token.ThrowIfCancellationRequested();
            return await Task.Run(() => store.Open(video, password, account), token);
        }
    }

    private void ExportDevice()
    {
        using var picker = new Intent(Intent.ActionCreateDocument);
        picker.AddCategory(Intent.CategoryOpenable);
        picker.SetType("application/octet-stream");
        picker.PutExtra(Intent.ExtraTitle, "设备申请.svrequest");
        LaunchPicker(picker, SaveDevice);
    }

    private void LaunchPicker(Intent picker, int request)
    {
        try { StartActivityForResult(picker, request); }
        catch (ActivityNotFoundException) { SetStatus("这台设备没有可用的文件选择器。"); }
    }

    protected override async void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode == PickAccountText) pickingAccountText = false;
        if (resultCode != Result.Ok || data?.Data is not { } uri || lifetime.IsCancellationRequested) return;
        try
        {
            if (requestCode == PickAccountText)
            {
                if (importAccountText != null) await importAccountText(uri);
                return;
            }
            if (requestCode == SaveDevice)
            {
                using var device = OpenOfflineDevice();
                using var output = ContentResolver!.OpenOutputStream(uri, "wt") ?? throw new IOException("无法保存设备申请。");
                output.Write(device.ExportSubjectPublicKeyInfo());
                status.Text = "已保存设备申请文件，请发给管理员。";
                return;
            }
            if (requestCode == PickConfig)
            {
                if (!DisplayName(uri).EndsWith(".svlicense", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("请选择 .svlicense 授权文件，原有授权保持不变。");
                using var input = ContentResolver!.OpenInputStream(uri) ?? throw new IOException("无法读取授权文件。");
                if (licenses is null) throw new InvalidOperationException("离线授权不可用。");
                var permission = licenses.Import(input);
                status.Text = $"已导入 {permission.Videos.Count} 部视频的授权，{OfflineTerm.Describe(permission.Expires)}。";
                return;
            }

            if (requestCode != PickMedia) return;
            string name = DisplayName(uri);
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("正在读取 ZIP 目录…");
                var videos = await Task.Run(() =>
                {
                    using var input = new DocumentFile(ContentResolver!, uri);
                    return ZipVideo.List(input.Stream, lifetime.Token);
                }, lifetime.Token);
                if (lifetime.IsCancellationRequested) return;
                AddItems(videos.Select(entry => new MediaItem(uri, name, entry)));
                SetStatus(videos.Count == 0 ? "ZIP 中没有支持的视频。" : $"已列出 {videos.Count} 个视频。点击列表播放。");
                if (videos.Count > 0) SetLibraryVisible(true);
                return;
            }
            var item = new MediaItem(uri, name, null);
            AddItems([item]);
            await Play(item);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { if (!lifetime.IsCancellationRequested) status.Text = error.Message; }
    }

    private string DisplayName(Uri uri)
    {
        using var cursor = ContentResolver!.Query(uri, ["_display_name"], null, null, null);
        return cursor is not null && cursor.MoveToFirst() ? cursor.GetString(0) ?? "视频" : uri.LastPathSegment ?? "视频";
    }

    private void AddItems(IEnumerable<MediaItem> results)
    {
        foreach (var item in results)
            if (!items.Any(old => old.Uri.Equals(item.Uri) && old.Archived?.Index == item.Archived?.Index))
                items.Add(item);
        items.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        UpdateVideoList();
    }

}
