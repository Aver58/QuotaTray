# CodexQuotaTray

适用于 Windows 10（1607 及以上）和 Windows 11 x64 的任务栏托盘额度组件。左键打开三行浮窗，同时查看 Codex、火山引擎 Agent Plan 和 Antigravity。右键通过 **托盘图标来源** 选择任务栏图标和提示显示的服务。

## 下载和运行

1. 从下载页或 GitHub Releases 获取 Windows x64 原生便携包。 [下载页](https://codex-quota-tray-aver58.pages.dev/) · [GitHub Releases](https://github.com/Aver58/QuotaTray/releases/latest)
2. 解压 ZIP 并双击 `CodexQuotaTray.exe`。v0.6.0 起使用 Win32 界面和 Native AOT 单文件发布，运行时无需安装 .NET。v0.5.7 的轻量包仍需要 .NET 10 桌面运行时。
3. 左键单击托盘图标打开浮窗。移入浮窗会展开百分比，移开后收成三个居中的圆环。悬停圆环可看重置时间，单击可看详情。在圆环上按住左键拖动即可移动浮窗，靠近四个屏幕边沿时自动吸附，也可在浮窗右键菜单中选边。切换到其他窗口时浮窗和详情保持打开，默认置顶，可通过右键菜单中的 **置顶浮窗** 切换。要退出程序，在托盘右键菜单中选择 **退出**。

换电脑时，在目标电脑登录对应服务，或在 **设置** 配置火山引擎。需要登录 Windows 后自动启动时，在托盘图标的右键菜单勾选 **开机启动**。该设置仅对当前 Windows 用户生效，再点一次可取消。

## 自动更新

组件通过 HTTPS 匿名读取 Cloudflare 上的稳定版清单，在启动时及每 6 小时检查更新。原生版沿用便携清单，旧轻量包可从自己的清单升级为同一个原生 EXE。右键托盘选择 **检查更新** 可立即执行，也可关闭 **自动更新**。用户无需安装 GitHub CLI 或登录 GitHub。也可以退出组件后用新 EXE 替换原文件。

客户端按版本号选择更新，核对 ZIP 大小、SHA-256 和 EXE 版本，在原位置替换并重启。程序目录需要允许当前 Windows 用户写入。若新版启动失败，助手尝试恢复旧程序。

## 每个用户配置自己的账号

- **火山引擎**：点击浮窗中的火山引擎一行，首次使用会打开设置。在 **Access Key ID** 和 **Secret Access Key** 填入自己的 IAM 密钥并保存。下次打开设置将隐藏已有密钥，勾选「更换已保存的密钥」可更新。额度查询需要 Ark Agent Plan 读取权限，账户余额需要 `billing:QueryBalanceAcct`。
- **Codex 与 Antigravity**：在这台电脑上登录各自客户端。Antigravity 的实时额度需要桌面端正在运行。
- **存储与传输**：个人设置存于 `%LOCALAPPDATA%\CodexQuotaTray\settings.json`。Access Key ID 以明文保存，Secret 由当前 Windows 用户的 DPAPI 加密。火山引擎请求在本机签名；Cloudflare 更新站仅提供版本清单和程序包。分享时只拷贝便携 ZIP 或 EXE。

## 可以查看什么

Codex 和火山引擎浮窗优先显示 5 小时剩余额度，缺失时显示周额度。火山引擎还可显示日、月额度作为补充。Antigravity 圆环和选用 Antigravity 的托盘图标共用设置中的额度池，悬停可查看模型组和周期。

详情卡会贴着浮窗向屏幕内侧打开。Token 图支持近 24 小时和近 7 天，悬停可查看对应时段和完整用量。Codex 和 Antigravity 的 24 小时图每 15 分钟一柱，火山引擎每小时一柱，近 7 天视图均为每日一柱。

圆环和百分比按额度状态变色。用量达到 70% 时为黄色，达到 90% 时为红色，其他可用读数为绿色。图标和配色的出处见[图标来源与许可](CodexQuotaTray/Assets/Providers/NOTICE.txt)。

| 来源 | 额度面板 | 数据来源 |
| --- | --- | --- |
| Codex | 5 小时和周剩余额度、重置时间、今日及近 7 天 token。重置卡行显示数量，各张卡的到期时间在下方按日期列出。 | 使用本机 Codex 登录查询 `wham/usage` 和重置卡明细。实时额度读取失败时尝试使用本地会话记录，按本地日期统计 token。 |
| 火山引擎个人 Agent Plan | 5 小时、日、周、月 AFP 额度及重置时间，可用余额与现金余额。Token 图以北京时间显示套餐内及超额调用的 Token 用量。 | 在设置中填写具有 Ark 用量读取权限的 IAM Access Key。调用明细约延迟 0.5–1 天，由 [GetUsageDetails](https://docs.volcengine.com/docs/ark/get-usage-details-api?lang=zh) 提供。余额查询还需要 `billing:QueryBalanceAcct` 权限。节省计划余额可在火山引擎控制台查看。 |
| Antigravity | Gemini 和 Claude + GPT 两组的 5 小时与周已用比例、剩余比例和重置时间，以及本机最近 7 天逐日 token 数。圆环和托盘图标默认显示剩余最少的额度池，可在设置中固定为其中一个。 | 实时额度取自已登录且正在运行的 Antigravity 桌面端。每日 token 汇总自本机 Antigravity 会话数据库。 |

在 **设置** 可设置刷新间隔（默认 15 秒）、Codex 主目录和托盘提示使用的重置窗口（5 小时或周额度）。当前用户配置保存在 `%LOCALAPPDATA%\CodexQuotaTray\settings.json`。火山引擎 Secret Access Key 通过 Windows DPAPI 加密并绑定当前用户。

## 从源码构建

构建机需要 .NET 10 SDK 和 Visual Studio 2022 或更高版本的「使用 C++ 的桌面开发」工具集。在仓库根目录运行以下命令。

```powershell
dotnet build .\CodexQuotaTray.sln -c Release
.\scripts\Build-Release.ps1
```

`dist/` 中会生成原生便携 ZIP 和带 `-lightweight` 后缀的兼容副本，每个 ZIP 都只含同一个 EXE。GitHub Release 只上传原生便携 ZIP。更新服务先将两个文件名放入 R2 的 `downloads/`，再更新对应的 `latest.json` 和 `latest-lightweight.json`，让旧轻量版也能自动升级。Cloudflare Pages 的站点配置位于 `release-site/`。独立部署的维护者需将 `ReleaseUpdater.cs` 中的站点地址改为自己的 HTTPS 域名。

| 目录 | 内容 |
| --- | --- |
| `CodexQuotaNative/` | Win32 浮窗、详情、托盘和设置窗口 |
| `CodexQuotaTray/` | 旧 WPF 界面与原生版共用的设置、展示和自动更新代码 |
| `CodexQuotaCore/` | 三种来源的额度读取与本地用量统计 |
| `CodexQuotaSmoke/` | 在终端读取并显示 Codex 额度的诊断工具 |

本项目源码采用 [MIT 许可证](LICENSE)。
