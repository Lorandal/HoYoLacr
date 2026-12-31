# 第三方组件与素材

HOYO LACR+ 是独立开发的非官方项目，与米哈游、HoYoverse 及下列项目没有官方合作或隶属关系。各游戏的名称、商标、标识、角色、美术及相关内容归各自权利人所有。下列软件许可仅适用于相应项目。

## 从源码准备桌面组件

公开源码不随附下表中的 EXE 或 ZIP。在 Windows 上打开 PowerShell，从本文件所在目录运行下面的命令。第一条只检查本地文件，第二条按需联网补齐缺失的文件。

```powershell
.\desktop\prepare-dependencies.ps1 -VerifyOnly
.\desktop\prepare-dependencies.ps1 -Download
```

不传参数时只做本地检查。脚本只访问表中固定版本的 GitHub 发布附件及其发布文件存储，按字节数和 SHA-256 验证后保存到 `desktop/Components/`。脚本不执行组件，不解压 ZIP，不调用构建脚本。

| 上游发行版与许可 | 文件名 | 字节数 | SHA-256 |
| --- | --- | ---: | --- |
| [genshin-fps-unlock v3.6.1](https://github.com/34736384/genshin-fps-unlock/releases/tag/v3.6.1) · [MIT](desktop/Components/hk4e.LICENSE.txt) | `unlockfps_nc_signed.exe` | 3514760 | `9112fbe64c1cba4a1537c4467ad153d9d37b2d50fad5a70de6a10cb8f09bbf8d` |
| [PetitPlanet_fps_unlock v1.2.1](https://github.com/AizawaHikaru233/PetitPlanet_fps_unlock/releases/tag/v1.2.1) · [MIT](desktop/Components/hyg.LICENSE.txt) | `PetitPlanetFPSUnlocker.exe` | 1041793 | `1643f825fb5983501d36cea752b5574710bf5c1e7e41150d71fcdb4fff78271c` |
| [TouchUILaunch 0.7.1 Standard](https://github.com/Jerry12228/TouchUILaunch/releases/tag/0.7.1) · [GPL-3.0-only](https://github.com/Jerry12228/TouchUILaunch/blob/2a0ef7da146a70725233fc5c1b318f82537a1273/LICENSE) | `TouchUILaunch-v0.7.1-win-x64-standard.zip` | 793587 | `32aedf6368322dc38aea13063669e0bd31e15151f717caac4e2289cef7162bc3` |

**离线准备**可从上表对应发行页取得同名原件，放入 `desktop/Components/` 后执行 `-VerifyOnly`。不要改名、重压缩或使用其他版本替代。下载中断时保留已通过校验的文件，恢复网络后可重试。已有文件不匹配时脚本会停止且不会覆盖，请先核实版本与来源。若安全软件告警，请停止操作并保留告警记录。摘要只能核对文件是否一致。

发布含这些组件的安装包时，应保留上游版权和许可文本。TouchUILaunch 的 [发行清单](https://github.com/Jerry12228/TouchUILaunch/releases/download/0.7.1/release.json) 指向[对应源码提交](https://github.com/Jerry12228/TouchUILaunch/tree/2a0ef7da146a70725233fc5c1b318f82537a1273)。随包保留 `LICENSE`、`THIRD-PARTY-NOTICES.txt` 及 `licenses/` 中 GI/SR、HDE64、MinHook 的声明。再分发前请按 [GPL 第 6 条](https://spdx.org/licenses/GPL-3.0-only.html) 核实完整对应源码的提供方式，并在下载处明确说明获取途径。

## 其他构建依赖和资源

- [WebView2 SDK 1.0.4402.50](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4402.50) 与 [QRCoder 1.10.0](https://www.nuget.org/packages/QRCoder/1.10.0) 由 NuGet 按 [项目文件](desktop/Launcher.csproj) 和[锁定清单](desktop/packages.lock.json) 还原。保留 [WebView2 许可与声明](desktop/Components/WebView2.LICENSE.txt) 及 [QRCoder MIT 许可](desktop/Components/QRCoder.LICENSE.txt)。
- 安装包构建使用 [NSIS 3.13 工具包](https://github.com/tauri-apps/binary-releases/releases/tag/nsis-3.13) 和 [Microsoft WebView2 引导程序](https://developer.microsoft.com/microsoft-edge/webview2/)。[安装包构建脚本](installer/build.ps1) 单独核验工具包摘要及引导程序的发布者签名。运行环境使用 [.NET Desktop Runtime 10](https://dotnet.microsoft.com/download/dotnet/10.0)。
- 通用操作图标来自 [Miuix Icons 0.9.4](https://github.com/compose-miuix-ui/miuix/tree/v0.9.4)，已转换为 SVG 路径并调整部分图标，见 [Apache-2.0 许可与修改说明](desktop/Miuix.LICENSE.txt)。
- [Inter](https://github.com/google/fonts/tree/main/ofl/inter) 为保留可变字重的拉丁子集，光学尺寸固定为 14，适用 [SIL OFL 1.1](desktop/Components/Inter.LICENSE.txt)。应用资源中的 MiSans VF 和 MiSans L3 归小米所有，见[官方字体页](https://hyperos.mi.com/font/download)与[字体许可协议](desktop/Components/MiSans.LICENSE.txt)。使用时保留版权、协议及字体署名，不单独分发 MiSans 字体文件。
- 图鉴与物品资料参考 [Wish](https://github.com/hugedog233/Wish/tree/01bdb195e4cb5a3ee022d32626afab36217eee6c)、米游社游戏百科、[星布谷地 BWIKI](https://wiki.biligame.com/xbgd/星海唤舟) 和 [Miliadex](https://miliadex.com/zh/cosmetics)。游戏宣传图片、图标及图鉴素材保留原始归属，复用或再分发需另行确认授权。

上述安装工具、字体和图鉴资源不由 `prepare-dependencies.ps1` 获取。请勿将本地下载的工具、第三方程序和资源包一并提交到公开源码仓库。
