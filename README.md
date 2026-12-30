# WPF 加密视频播放器

> **[打开图文使用说明](docs/user-guide.md)**　适用于 Windows 1.2.15 和 Android 1.2.12 离线版，包含安装、成员授权、播放、管理签发和录屏。离线版无需运行旧版联网服务。

.NET 8 WPF x64，要求 Windows 10 2004 或更高版本。开发者将 MP4/MKV 转为 `.svideo`，按账号授予播放权限。播放器内置登录、设备绑定、暂停、拖动、循环和 Windows 录屏防护。

## Windows 安装与录屏（1.2.15）

播放普通或加密视频时自动尝试 D3D11VA 硬件解码，使用 Direct3D 视频处理器转换画面并通过共享纹理显示。分辨率旁显示实际播放模式，鼠标悬停可查看显卡型号。设备或格式不支持时自动使用 CPU 软解。支持硬件加速的电脑可运行 `dotnet run --project tests/RecordingSmoke -c Release -- --gpu` 检查硬解、颜色、跳转及回退。

Windows 版默认开启「连续播放」。本节自然结束后，播放器会在 3 秒倒计时内预加载下一节，准备好首帧后等待倒计时结束。可点「立即播放」或「取消本次」。如需播放密码，验证后才能继续加载。最后一节播完即停，单集循环优先。

双击 `SecureVideo-Setup-x64.exe` 自动安装并启动。已有版本按当前用户的安装记录覆盖更新，保留原快捷方式设置。首次安装默认使用 `%LOCALAPPDATA%\Programs\SecureVideoPlayer`。安装前请先保存录屏并关闭播放器。离线授权、设备密钥和本机播放密码保存在安装目录外。

进入播放器后，右下角「录制屏幕」可录当前显示器全屏或用鼠标框选区域（至少 32 × 32 像素，松开确认，Esc 取消）。默认录制系统声音，可独立开启麦克风或关闭两项。框选只限制画面，系统声音来自默认输出设备。点击浮动条「停止录制」，MP4 默认写入「视频」，可在录制菜单更改目录及视频名称，默认名称为日期加当天序号。播放器窗口保留录屏保护，录制与加密视频播放互斥。拖动视频与右侧播放列表或管理工具之间的分隔条可调节宽度。

勾选「连续录制」可用 Windows 本机 OCR 识别标题、进度及倍速。在右侧录屏抽屉可单独框选画面、标题、进度及倍速。每项位置会保存，后续可单独重选。每集按剩余视频时长除以倍速计时，间隔 5 秒后新标题稳定才继续。源播放器需自行切集，文字须保持可见。操作和限制见[自动录制说明](docs/user-guide.md#record)。

开发环境请重新运行 `scripts/Install-FFmpeg.ps1`，将录制组件和校验清单一并更新。运行 `dotnet run --project tests/RecordingSmoke -c Release` 可用测试窗口和合成音频验证录制。

## 离线授权（1.2）

安装新版 Windows 播放器或 Android 播放器。Windows 的「授权」工具提供打开播放器的入口。播放器使用离线许可，签发和播放都无需启动网络授权服务。

1. 在已有授权库的 Windows 主机登录程序员或管理员。原有创建者账号首次正确登录时升级为程序员。程序员可以创建、启用或停用管理员和普通成员，并解密授权库中已登记的视频。管理员可以创建、启用或停用自己创建的成员，并加密、解密和授权自己的视频。
2. 选中已启用的普通成员，点「生成离线账号」。选择天数、截止日期或永久，指定视频或包含本人所有已登记和今后新加密的视频。把复制的完整账号和成员密码分别交给成员，Windows 或 Android 均可离线登录。首次登录要粘贴完整的 `SV1-` 账号。记住账号后可选下拉列表或输入短名称，再输入密码。按天数从各设备首次登录当天起算。管理员本人可在电脑点「生成我的手机播放账号」，仅供本人播放。
3. 如需绑定设备，请改用「签发授权文件」。在抽屉中选择有效期、视频和设备申请，签发后将文件发给该设备。按天数从签发时刻起算。
4. 「•••」菜单用于停用、启用和删除。完全离线时，已发出的权限无法远程撤回，账号和密码可转发，清空本地记录会影响首次登录计时。限制设备使用请选设备授权。永久或全部视频授权请谨慎发放。

两端会保存成功导入的 `.svlicense` 副本。重启优先验证上次导入的授权，若失效则查找较早的有效本机授权。误选普通文件不会覆盖原授权。Android 顶栏提供「登录」，横屏全屏点画面可显示控制栏，点分辨率可查看界面加速与视频解码状态。

成员可以点击「修改密码」设置本机播放密码。首次设置至少输入 3 个字符，之后修改需验证旧密码。设置后，每次打开已授权的加密视频时需要输入该设备的播放密码。密码按设备保存，其他设备可各自设置。

管理操作依赖你的 Windows 用户可读取原授权库。成员设备持有设备私钥和对应的离线授权。播放器安装包内置发行方公钥。旧视频可沿用原授权库里的密钥，未登记加密者的旧视频可由程序员处理。旧账号如果没有创建者记录，当前由程序员管理。设备重装导致设备密钥丢失时需重新签发。

如需自行打包，使用 `Server.exe export-config` 导出原授权库的验证公钥，将 JSON 中的 `SigningPublicKey` 内容另存为 PEM 文件，再用 `-p:OfflineIssuerFile=<PEM 文件绝对路径>` 发布 Windows 和 Android 播放器。授权库无需随客户端分发。离线权限可用 `dotnet run --project tests/OfflineSmoke -c Release` 验证。

## 在另一台电脑继续开发

1. 在新电脑安装 Git、Codex 和 .NET 8 SDK。在 PowerShell 克隆项目：

   ```powershell
   git clone https://github.com/LJF990/sp.git
   Set-Location sp
   ```

2. 在 Codex 中打开克隆得到的 `sp` 文件夹，新建聊天继续开发。Git 仓库包含源码和提交历史。需要沿用旧聊天里的决策时，可以把需求、当前进度和下一步整理成一份本地交接笔记带过去。
3. 在项目目录运行 `.\scripts\Install-FFmpeg.ps1`，再运行 `dotnet build .\Player\Player.csproj -c Release`。如果已经带上脚本所需的原版 FFmpeg ZIP，可用 `.\scripts\Install-FFmpeg.ps1 -Archive 'D:\工具\ffmpeg.zip'` 本地安装。运行 `dotnet run --project tests/OfflineSmoke -c Release` 验证离线授权。
4. 如需构建 Android 版，另装 .NET 9 SDK、Android 工作负载、JDK 17 和 Android SDK API 35。运行 `dotnet build Mobile/Mobile.csproj -c Release -t:SignAndroidPackage` 生成 APK。覆盖更新已分发的 APK 时，应在仓库外安全迁移并继续使用原签名密钥，保留原应用 ID。

如果收到了 `SecureVideo-Source.bundle`，可用 `git clone -b main 路径\SecureVideo-Source.bundle sp` 在新电脑离线恢复源码和提交历史。有网络后，在 `sp` 内运行 `git remote set-url origin https://github.com/LJF990/sp.git` 连接 GitHub。依赖首次下载仍需要网络或已有的本地缓存。

如需构建能验证原有离线授权的播放器，从原管理电脑单独复制发行方**公钥** `artifacts/offline-issuer.pem`。构建时加上 `-p:OfflineIssuerFile=<公钥文件的绝对路径>`。

旧视频的管理操作依赖原授权库。默认路径是 `%LOCALAPPDATA%\SecureVideo.Server\vault.dat`，设置过 `SVIDEO_VAULT` 时以该目录为准。授权库受原 Windows 用户的 DPAPI 保护，单独复制到新电脑通常无法读取。可以先在新电脑迁移代码，继续用原管理电脑给旧视频签发授权。成员换电脑观看时，从新设备导出申请并重新签发，原加密视频可继续使用。

## 旧版联网流程（1.0）

本机项目已初始化时，双击 `Start-Player.cmd` 启动播放器和本机授权服务。脚本首次在全新环境运行时会提示创建管理员。播放和管理都从播放器窗口进入：

- 登录后可直接播放本地 MP4/MKV。加密视频（`.svideo`）归属加密时的管理员账号，该管理员可播放、导出和授权，普通成员获得该视频授权后可播放。
- 旧版数据库中没有加密人记录的 `.svideo` 会提示「权限不足」。用对应的管理员账号重新加密原视频，再为成员授权。
- 管理员联网登录后会看到「管理员工具」，可以加密视频、解密导出原格式、创建普通成员和按视频授权。登录前、普通成员登录、离线登录和退出后会隐藏工具栏。
- 加密文件默认保存到 Windows 的「视频」文件夹。可在管理员工具中选择其他文件夹，或点「默认」恢复。输出沿用原视频文件名并改用 `.svideo` 扩展名。同名文件会保留。
- 创建成员时可设置账号有效期（1–3650 天）、设备上限（1–20 台），以及加密视频是否允许离线播放。给成员分配视频时可另设有效天数，留空时随账号有效期。已有成员和视频授权沿用原有设置。正常播放不会写出明文文件，管理员主动选择解密导出时会写出明文文件。

安装 .NET 8 Desktop Runtime 和 ASP.NET Core Runtime。开发或首次构建还需 .NET SDK。如需创建独立的测试账号和示例视频，在 PowerShell 中运行：

```powershell
.\scripts\Start-LocalDemo.ps1
```

首次运行会提示给本机 `demo` 账号设置密码，并生成一段测试视频。脚本启动授权服务和播放器，在终端显示加密文件的路径。登录后选择该文件。用自己的视频测试可传 `-Source 'D:\视频\输入.mkv'`。本机数据存放于 `artifacts/local-demo`，授权端口为 `127.0.0.1:5185`。

## 播放列表

登录后可添加一个或多个视频，也可加载整个文件夹。文件夹中的 MP4、MKV 和 `.svideo` 会从子文件夹一起加入。列表按文件名开头的数字从小到大排序，无数字开头的文件按名称排在后面。双击列表项，或选中后点「播放所选视频」，即可切换播放。长文件名和完整路径可以用列表底部的横向滚动条查看。

登录页会填入本机上次成功登录的账号，密码仍需输入。使用本机授权配置时，直接打开播放器也会在登录前尝试启动当前项目的授权服务。

## ZIP 播放

在 Windows 点「打开 ZIP」后，播放器只读取压缩包目录，将包内子目录中的视频连同路径加入右侧列表。双击条目或选中后点「播放所选视频」才会开始读取内容。支持普通 ZIP 中的 MP4、MKV 和 `.svideo`，其中 `.svideo` 仍需账号授权。视音频数据不会完整载入内存，也不会解压到磁盘。压缩条目的定位可能需要重新读取经过的内容，拖到大视频的较远位置可能较慢。带密码的 ZIP、RAR 和 7z 不在本版支持范围内。

## Android

安装 `artifacts/SecureVideo-Android-Offline.apk`。适用于 Android 8.0 或更新版本的 ARM64 手机和 x64 模拟器。点击「添加视频」，可直接播放手机内的 MP4/MKV，或先列出 ZIP 条目再点击播放。编码支持取决于设备的 Android 解码器。

播放 `.svideo` 时，在手机上点「登录」，导入电脑导出的账号 TXT 或粘贴完整离线账号，再输入密码。使用设备绑定授权时，在「授权设置」里导出手机设备申请，并导入为这台手机签发的 `.svlicense`。管理和加密功能由 Windows 版提供。

开发构建使用 .NET 9 Android 工作负载、JDK 17 和 Android SDK API 35。安装好工具后运行 `dotnet build Mobile/Mobile.csproj -c Release`，签名 APK 在 `Mobile/bin/Release/net9.0-android`。Windows 上的 Android 原生构建工具如无法识别中文路径，可使用纯英文路径或目录联接。

## 播放快捷键

| 快捷键 | 操作 |
| --- | --- |
| 空格 / K | 播放或暂停 |
| ← / → | 后退或前进 5 秒 |
| ↑ / ↓ | 调整音量，每次 5% |
| M | 静音或取消静音 |
| F / F11，或双击画面 | 切换全屏 |
| Esc | 退出全屏 |
| `[` / `]` | 降低或提高倍速 |
| R | 恢复 1× |
| Home | 回到视频开头 |
| S | 停止 |
| Ctrl+O | 打开视频 |

播放时鼠标静止 3 秒会隐藏进度条和控制按钮，移动鼠标即可显示。暂停、拖动进度条或打开倍速菜单时控制栏保持可见。

底部菜单提供 0.5×、0.75×、1×、1.25×、1.5×、1.75× 和 2×。变速时保留原音高。

## 开发者管理

在已有授权库的 Windows 主机上安装 `artifacts/授权.exe`，打开「授权」并点击「打开播放器」即可启动本机授权和播放器。系统自动选择空闲端口。授权服务在窗口打开期间运行。账号由授权库管理，所有设备登录同一服务时使用原有账号。

其他电脑和手机使用时，在授权主机上勾选 HTTPS，选择设备信任的证书（PFX）并填写可访问的服务地址，启动后点击「导出连接配置」。Windows 在「授权」中点击「导入连接配置」或将配置放到播放器安装目录，Android 在播放器的「授权设置」中导入。导出的 `player.json` 只包含服务地址和验证许可签名的公钥。授权库存放于当前 Windows 用户的本地目录，已有的 `SVIDEO_VAULT` 设置也适用。

重新制作安装包需要安装 Inno Setup。将授权程序发布到安装脚本的输入目录，再编译安装脚本。

```powershell
dotnet publish Authorization/Authorization.csproj -c Release -r win-x64 --self-contained true -o artifacts/authorization-installer-payload -p:DebugType=None -p:DebugSymbols=false
ISCC.exe scripts/Authorization-Installer.iss
```

开发者在授权服务器上操作。用同一个 Windows 用户运行管理命令和授权服务，DPAPI 将加密库绑定到这个用户。将库目录设置为仅该 Windows 用户及系统管理员可访问的专用位置。分发给成员时，授权服务应运行在开发者控制的主机上，成员电脑只安装播放器。

```powershell
.\scripts\Install-FFmpeg.ps1
dotnet build SecureVideo.sln -c Release

New-Item -ItemType Directory -Path .\artifacts -Force | Out-Null
$env:SVIDEO_VAULT = 'D:\SecureVideoVault'
$server = '.\Server\bin\Release\net8.0-windows\Server.exe'
& $server init
& $server add-user user01 30 1
& $server add-admin admin01 3650 1
$media = & $server import admin01 'D:\视频\输入.mp4' 'D:\视频\输出.svideo'
& $server grant user01 $media
& $server export-config 'https://video.example.com:7443' '.\artifacts\player.json'
```

`add-user` 依次接收账号、有效期天数和设备上限，然后在终端读取初始密码。其他管理命令为 `disable-user ACCOUNT`、`renew-user ACCOUNT DAYS`、`reset-devices ACCOUNT` 和 `revoke ACCOUNT MEDIA_ID`。原始视频由开发者保管。播放器 API 不返回用户列表。加密登记、导出、创建成员和分配权限由服务端校验管理员角色和设备签名。

正式服务使用受信任的 HTTPS 证书。以下示例用 7443，也可以选其他端口。导出配置时使用电脑和手机都能访问的 HTTPS 地址及对应端口。Windows 可把导出的文件放到 Player.exe 旁边命名为 `player.json`，或传给 `Start-Player.cmd`。Android 可从「授权设置」导入同一份文件。通过运行服务的 Windows 用户安全配置证书密码。

```powershell
$env:ASPNETCORE_Kestrel__Certificates__Default__Path = 'D:\证书\video.pfx'
& $server serve --urls 'https://0.0.0.0:7443'
```

用导出的配置发布客户端。构建将服务器公钥和 FFmpeg 文件哈希嵌入播放器，使用 Obfuscar 混淆托管代码并隐藏字符串。提供 Windows SDK 的 SignTool 路径和代码签名证书指纹后，脚本会签名并验证应用组件。发布目录中的 `player` 才是给观众的文件，无需打包授权服务器或其数据库。播放器内的 FFmpeg 为 LGPL 动态库，发行时保留许可证和对应的源代码获取信息。

```powershell
.\scripts\Publish-Player.ps1 -Config '.\artifacts\player.json'
# 签名参数  -SignTool <signtool.exe 路径> -CertificateThumbprint <指纹>
```

FFmpeg 来源：[固定版本的构建和许可证信息](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-11-24-12-41)，[对应的 FFmpeg 源码](https://github.com/FFmpeg/FFmpeg/tree/a8029b6528)。

## 授权和录屏边界

- 每部视频有独立的 AES-256-GCM 内容密钥。许可签名绑定账号、设备、视频和到期时间。服务器为设备公钥封装该片的密钥，客户端没有全库密钥。续发许可证更新授权时限，同一密文使用同一内容密钥。
- 在线播放期间会定期复查权限。普通成员获准离线时，最多可播到最后一次授权后一小时，且受账号、视频和会话到期限制。管理员在当前设备取得自己视频的许可后可离线不限时播放，离线登录仍需密码，管理功能仍需联网。长期离线设备必须重新联系服务端才会收到撤权结果。
- FFmpeg 从认证过的内存流读取。应用不创建明文视频文件。播放后清空可控缓冲区，Windows 分页、系统转储、原生解码器缓冲以及管理员级内存访问仍由运行环境控制。
- 使用 `WDA_EXCLUDEFROMCAPTURE` 将播放器窗口从受支持的 Windows 捕获路径中排除。保护不可用时停止播放。外部相机、采集卡和高权限采集仍可能取得画面。混淆和完整性校验可以增加逆向成本，已取得本机控制权的攻击者仍可能从播放进程提取密钥或画面。

## 验证

```powershell
dotnet build SecureVideo.sln -c Release
dotnet run --project tests/Smoke/Smoke.csproj -c Release -- (Get-Location).Path
```

将环境变量 `SVIDEO_TEST_PUBLISH` 设为 `1` 可额外用混淆后的发布包验证同一套 WPF 登录和播放流程。

测试在交互式 Windows 桌面运行，使用临时授权库和动态分配的本机端口。它生成合成的 MP4/MKV，验证容器篡改和截断、认证解码与拖动、在线登录、断网缓存、恢复联网后撤销授权，以及管理员导出还原、普通成员越权拒绝、两种角色的面板可见性和本地视频播放。
