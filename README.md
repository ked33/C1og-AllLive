<p align="center">
    <img width="128" src="/Assets/Logo.png" alt="All Live logo">
</p>
<h2 align="center">聚合直播</h2>
<p align="center">
聚合多个站点，简简单单看直播。
</p>

<p align="center"><b>本仓库为社区修改版（fork：<a href="https://github.com/ked33/C1og-AllLive">ked33/C1og-AllLive</a>），基于 xiaoyaocz/AllLive（MIT License）二次开发，与上游 Microsoft Store 官方应用相互独立。</b></p>


![Screenshot](/Assets/UWP2.png)


## 支持直播平台：

- 🐅 虎牙直播

- 🐟 斗鱼直播

- 📺 哔哩哔哩直播

- 🎵 抖音直播

## 安装方式

### 上游官方商店版（xiaoyaocz 发布）

如果你只需要上游作者维护的商店版本，可以直接从 Microsoft Store 安装（与下方本 fork 的社区构建包名不同，互不影响）：

<p align="left">
    <a title="从 Microsoft Store 中获取上游官方版" href="https://apps.microsoft.com/detail/9n1twg2g84vd" target="_blank">
        <img src="https://get.microsoft.com/images/en-US%20dark.svg" width=120 />
    </a>
</p>

上游商店版应用名为“聚合直播”，商店购买或赞助收益归上游作者 `xiaoyaocz`；相关链接指向原作者商品页。

### 本 fork 的社区构建（GitHub Actions 安装包，x64）

本仓库的 Actions 产物与上游商店版使用完全独立的包身份：包名（Identity Name）为 `ked33.AllLive`，发布者为 `CN=ked33`（未配置正式签名 Secrets 时自签名证书 Subject 同样为 `CN=ked33`），安装后在开始菜单显示为“聚合直播”。它不会覆盖上游 `xiaoyaocz` 商店版，版本检查也指向本 fork 仓库而非上游商店。构建成功后，按需下载：

| Artifact | 内容 | 用途 |
| --- | --- | --- |
| `AllLive-UWP-Packages` | `AllLive.cer`、`Install-AllLive.ps1`、`AllLive.UWP_<版本>_x64.msixbundle` | 安装、更新（不含依赖） |
| `AllLive-UWP-Dependencies-x64` | `x64/` 下的框架 `.appx` 包 | 单独补充依赖时使用 |

从 2.3.65.0 起，Actions 的 Windows x64 包内置本地签名与 B 站流转发服务。直接打开 AllLive 即会启动服务，关闭最后一个窗口后自动退出；无需运行旧 PS 启动脚本，也无需另装 .NET。最小化不会停止服务，诊断仍由“运行日志”开关控制。参见[内置服务说明](docs/bundled-local-service.md)。

安装和更新步骤：

1. 将 `AllLive-UWP-Packages` 的三个文件完整解压到同一目录，右键 `Install-AllLive.ps1` →“使用 PowerShell 运行”（Windows 11 可能需先点“显示更多选项”）。无需安装 PowerShell 7；从 PowerShell 7 启动也会自动交给 Windows 自带 PowerShell 5.1 执行。
2. 缺少本地依赖文件时，脚本会提示从同次 Actions 构建下载 `AllLive-UWP-Dependencies-x64`。把其中的 `x64/` 目录解压到脚本旁，或放到 `Dependencies/x64/`，重新运行即可自动安装依赖。系统已安装所需依赖时可直接继续更新，无需重复下载。
3. 需要导入证书时确认管理员授权。脚本将证书导入“本地计算机 → 受信任的人”，随后自动为当前用户安装或更新 AllLive。更新会关闭正在运行的 AllLive 窗口，无需先卸载，已有设置和收藏保留。
4. 出现 `[OK] AllLive ... installed.` 即完成；同版本或已装更高版本会跳过安装，不会降级。安装流程结束后会自动打开 AllLive，若启动失败，可按提示从开始菜单打开。结束时按回车关闭，失败时可查看具体错误；取消证书授权会停止后续安装。也可手动导入证书、双击 `.msixbundle`。

如执行策略阻止运行，可在解压目录打开终端，执行以下命令（仅本次进程绕过策略，不修改系统设置）：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Install-AllLive.ps1
```

需要跳过结束暂停时追加 `-NoPause`。自动启动不受该开关影响。如需手动补装依赖，可在依赖产物的解压目录打开 PowerShell，执行：

```powershell
Get-ChildItem -LiteralPath './x64' -Filter '*.appx' -File | ForEach-Object { Add-AppxPackage -Path $_.FullName -ErrorAction Stop }
```

签名逻辑保持原样：未配置完整签名 Secrets 时，每次构建都会生成新的自签名证书，因此需要导入对应版本的证书。`AllLive.cer` 与原产物中的版本化 `.cer` 是同一份证书，精简包只保留前者。

两个 Artifact 均使用 ZIP 的最高压缩等级 `9`。主产物不包含 CMD 启动器、依赖目录、重复证书和调试符号。MSIX 和依赖包本身已经压缩，主要体积收益来自精简文件；不要拆改已签名的 `.msixbundle` 内部内容。

### 测量“我的关注”启动耗时

2.3.95 起，启动时并行读取 SQLite 和创建界面，首屏先显示本地关注，头像与实时状态随后补齐。启用“运行日志”，完全退出应用，在仓库根目录运行下方命令。脚本只启动一次已安装的应用，保留窗口供实际操作，不关闭现有进程。

```powershell
& '.\.github\scripts\Measure-UwpStartup.ps1'
```

- `LaunchToPageMs` 从请求 Windows 启动到“我的关注”页面首次渲染。`LaunchToLocalMs` 延伸到第一张卡片或明确的空列表状态。脚本根据应用记录的渲染时间计算，日志写入和轮询延迟不会加到结果里。
- 比较有关注的正常启动时，只统计 `LocalState=card`。`empty` 表示没有关注，`filtered` 表示筛选后暂时没有可见项（例如隐藏未开播），`error` 表示加载失败。实时开播状态受网络影响，需单独评估。
- 建议同一台设备、相同主题和关注列表，独立启动至少 10 次，记录中位数和最慢值。重启电脑后的第一次启动单独记录。若超过目标，先对比 `BeforeAppMs`、`AppToPageMs` 与 `PageToLocalMs`，再查看 `AllLive.log` 中的 `[Startup]` 分段时间。真正的鼠标点击到显示、首次点击是否响应，可用录屏复核。

## 数据同步与账号 Cookie 安全

- **登录 B 站不会自动同步 Cookie**：扫码或手动登录仅将 Cookie 保存在本机应用设置中。
- **B 站 Cookie 只支持局域网内同步**：同步页已不再提供通过公网服务器发送/接收 B 站 Cookie 的功能。Cookie 只通过同步页底部的“哔哩哔哩 Cookie 局域网同步”在两台设备之间点对点直连传输：强制校验字面私网 IPv4 地址（拒绝域名与公网 IP），使用 8 位一次性配对码经 PBKDF2-SHA256（20,000 次迭代）派生密钥进行 AES-256-CBC 加密和 HMAC-SHA256 校验；接收监听在 5 分钟超时、成功一次或连续失败 5 次后自动关闭，离开同步页也会停止监听。
- **关注/历史/屏蔽词仍走原 SignalR 同步**：同步页的公网房间功能（`sync1.nsapps.cn`，由上游作者个人维护的非官方服务）只用于关注列表、历史记录和屏蔽关键词，客户端已删除其中全部 B 站 Cookie 收发接口。
- **手动备份文件注意**：设置页导出的本地备份 JSON 可能包含明文 `BiliCookie` 等登录态字段，请通过可信的局域网/U 盘等方式传输，不要上传到公开网盘或群聊。

## 项目结构

- `AllLive.Core` 项目核心库，实现获取各个网站的信息及弹幕。
- `AllLive.ConsoleApp` 基于AllLive.Core实现的控制台程序。
- `AllLive.UWP` 基于AllLive.Core实现的UWP户端。
- `AllLive.SignService` 内置本地签名与 B 站流转发服务（随社区构建打包）。


## 参考及引用
[https://github.com/wbt5/real-url](https://github.com/wbt5/real-url)

[https://github.com/lovelyyoshino/Bilibili-Live-API/blob/master/API.WebSocket.md](https://github.com/lovelyyoshino/Bilibili-Live-API/blob/master/API.WebSocket.md)

[https://github.com/IsoaSFlus/danmaku](https://github.com/IsoaSFlus/danmaku)

[https://www.cnblogs.com/sdflysha/p/20210117-douyu-barrage-with-dotnet.html](https://www.cnblogs.com/sdflysha/p/20210117-douyu-barrage-with-dotnet.html)

[https://github.com/BacooTang/huya-danmu](https://github.com/BacooTang/huya-danmu)

[https://github.com/TarsCloud/Tars](https://github.com/TarsCloud/Tars)

## 第三方组件与许可

- 上游 AllLive 按 MIT License 授权（原版权声明 `Copyright (c) 2021 xiaoyaocz` 已完整保留在根目录 `LICENSE` 中）。
- 仓库内嵌的腾讯 Tars（`AllLive.Core/Helper/TarsTup/`）采用 BSD 3-Clause License（原腾讯版权头已保留）；完整第三方许可条款、微软平台库条款（`Microsoft.UI.Xaml`、`Microsoft.NETCore.UniversalWindowsPlatform`）、FFmpeg LGPL-2.1-or-later / Zlib / MIT 声明、品牌 Logo 与内嵌脚本说明均收录在根目录 **[THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)**，并随安装包一并打包（MSIX 根目录 `THIRD_PARTY_NOTICES.txt`）。
- 本仓库不再打包微软专有字体文件 `SegoeFluentIcons.ttf`，图标统一使用操作系统主题符号字体（Windows 11 为 Segoe Fluent Icons，Windows 10 为 Segoe MDL2 Assets）。
- 已知第三方权利提示：`Assets/douyin-webmssdk.js` 与 `AllLive.SignService/Assets/douyin-webmssdk.js` 提取自抖音 `webmssdk`（头部标注 `@hua0512` 修改），未附带开源许可证；由于当前抖音弹幕本地 WebSocket 签名依赖它而保留。NuGet 依赖 `NSDanmaku 2.2.0` 在包元数据中未声明开源许可证。平台 Logo 与截图中的主播/赛事画面权利归各自权利人所有，不受根目录 MIT LICENSE 约束。

## 声明

- 本仓库为基于 [xiaoyaocz/AllLive](https://github.com/xiaoyaocz/AllLive)（MIT License）修改的社区版本，与上游作者、上游 Microsoft Store 应用以及各直播平台官方均无隶属或官方授权关系。
- 本仓库自身源代码按 [MIT License](LICENSE) 开源（许可以根目录 `LICENSE` 文本为准）；第三方组件与素材遵循其各自的许可证和权利声明（见 [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt)）。如需对外分发安装包或用于商业场景，请自行确认第三方组件及平台接口的使用条件。
- 本项目接口与签名适配参考了公开技术资料和社区研究成果（见上方“参考及引用”），部分平台签名逻辑包含本地脚本与逆向研究实现。各平台接口与风控规则可能随时变化，本项目不保证永久兼容，亦不对因使用本项目产生的账号限制、数据丢失或其他后果承担责任。请遵守各平台服务条款和适用法律法规，合理使用。
- 如果本项目包含的第三方素材或内容涉及您的合法权益，请联系本仓库维护者，我们会及时核实并处理。

## 上游项目赞助

以下赞助与应用商店链接均指向上游原作者 `xiaoyaocz`（与 fork 维护者无关；商店购买视为对上游作者的赞助）：

[爱发电（xiaoyaocz）](https://afdian.net/a/xiaoyaocz)

[上游官方应用商店购买](https://apps.microsoft.com/detail/9n1twg2g84vd)
