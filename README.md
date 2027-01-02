<p align="center">
  <img src="assets/app-icon.svg" width="88" height="88" alt="HOYO LACR+ 图标">
</p>
<h1 align="center">HOYO LACR+</h1>
<p align="center">
  <strong>非官方 Windows 启动器 · 活动日历与抽卡分析</strong><br>
  <sub>原神 · 崩坏：星穹铁道 · 绝区零 · 星布谷地 · 崩坏3</sub>
</p>
<p align="center">
  <a href="https://gitlab.com/Lorandal/HoYoLacr/-/releases/Beta.0.5.0.63"><img src="docs/badges/beta.svg" alt="Beta 0.5.0.63"></a>
  <img src="docs/badges/windows.svg" alt="Windows x64">
  <img src="docs/badges/runtime.svg" alt=".NET 10">
  <a href="#抽卡记录"><img src="docs/badges/uigf.svg" alt="UIGF 4.0 至 4.2"></a>
  <a href="LICENSE"><img src="docs/badges/license.svg" alt="MITNC 1.1"></a>
</p>
<p align="center">
  <strong><a href="https://gitlab.com/Lorandal/HoYoLacr/-/releases/Beta.0.5.0.63">GitLab 下载</a>　·　<a href="https://github.com/Lorandal/HoYoLacr/releases/tag/Beta.0.5.0.63">GitHub 下载</a></strong>
</p>
<p align="center">
  <a href="#核心功能">核心功能</a> · <a href="#游戏与区服">游戏与区服</a> · <a href="#抽卡记录">抽卡记录</a> · <a href="#安装与更新">安装与更新</a> · <a href="#开发与构建">开发与构建</a> · <a href="#致谢与数据来源">致谢</a> · <a href="#隐私与许可">隐私与许可</a>
</p>

## 核心功能

<table>
  <tr>
    <td width="50%" valign="top"><strong>游戏启动</strong><br>自动识别已安装的客户端，按游戏记住区服和显示设置。游戏运行后，可以切回游戏窗口或请求关闭游戏。</td>
    <td width="50%" valign="top"><strong>抽卡分析</strong><br>在逐抽记录、图表和卡片之间切换，查看各池保底进度、出金间隔和平均花费。</td>
  </tr>
  <tr>
    <td valign="top"><strong>动态活动</strong><br>在时间轴上查看活动日程和剩余时间。点卡池横幅打开公告，查看当期内容。</td>
    <td valign="top"><strong>实时便笺与签到</strong><br>关联米游社角色后，查看所支持游戏的体力恢复时间和每日任务进度，完成每日签到。</td>
  </tr>
  <tr>
    <td valign="top"><strong>兑换码提醒</strong><br>五款游戏的国服兑换码按游戏整理。新码和 24 小时内到期的码会有红点提示，点击即可复制。</td>
    <td valign="top"><strong>游戏截图</strong><br>从启动器打开所选游戏的截图，按日期浏览，选中多张一起整理。</td>
  </tr>
</table>

<p align="center">
  <a href="docs/home.png"><img src="docs/home.png" width="49%" alt="原神首页，右下角可启动游戏或打开设置"></a>
  <a href="docs/settings.png"><img src="docs/settings.png" width="49%" alt="启动设置，窗口模式、自定义分辨率与原神游戏 HDR"></a>
  <br><sub>游戏首页与启动设置 · 示例数据 · 点击图片查看大图</sub>
</p>

## 游戏与区服

| 游戏 | 国服 | 国际服 | B 服 | 特色启动选项 |
| --- | :---: | :---: | :---: | --- |
| 原神 | ✓ | ✓ | ✓ | 独立控制游戏 HDR、30–240 帧、移动端按钮、BetterGI 联启 |
| 崩坏：星穹铁道 | ✓ | ✓ | ✓ | 30、60、120 帧 |
| 绝区零 | ✓ | ✓ | ✓ | DirectX 12 |
| 星布谷地 | ✓ | ✓ | 待验证 | 30–240 帧、窗口或无边框模式下自定义分辨率 |
| 崩坏3 | ✓ | ✓ | 待验证 | 窗口模式与分辨率 |

表中 ✓ 表示支持识别和启动。国际服与 B 服可启动已识别的客户端。帧率、联启等启动增强及账号、签到、记录、截图服务仅对国服开放。

**第一次使用**　在首页选择游戏。如果没有找到国服客户端，点「定位游戏」，使用米哈游启动器的路径或手动选择游戏主程序所在文件夹。按 F5 可重新识别。识别到多个区服时，在「启动设置 → 启动区服」切换。游戏运行时请先退出再切换。

**启动显示**　在「启动设置」中选择窗口、无边框或全屏，并选择分辨率或手动输入宽高。「本次普通启动」会跳过本次显示设置、启动增强和 BetterGI 联启，保留已保存的选项。各游戏的显示效果以客户端为准。

<details>
<summary>查看 HDR、帧率和第三方工具的使用限制</summary>

- 《原神》的「游戏 HDR」独立于最大帧率，可选「跟随游戏」「开启」或「关闭」。仅修改游戏设置，退出后保留，不会切换 Windows HDR。此前同时开启「最大帧率」和「保持 HDR 开启」的用户会沿用开启状态。超过 120 帧时，部分场景可能导致游戏强制退出。
- 《星布谷地》国服先正常进入一次游戏，再开启最大帧率。窗口和无边框模式支持指定分辨率。帧率组件退出时可能还原本次游戏内修改的其他设置。
- 《原神》国服可在「联动启动」中选择本地 BetterGI 程序。未检测到时可前往 [BetterGI 官网](https://www.bettergi.com/) 下载。移动端按钮由帧率组件提供，关闭最大帧率时一并关闭。
- 旧触屏组件已移除，原有授权失效。《原神》《崩坏：星穹铁道》《绝区零》和《星布谷地》国服可在「触屏工具」中前往作者发布页，自行下载后选择本地程序。「打开工具」需要单独确认，普通启动不会自动打开。
- 第三方增强默认关闭，可能请求管理员权限、触发安全软件告警或带来账号风险。请先了解游戏服务条款，遇到拦截请停止使用，勿添加信任或排除项。

</details>

## 抽卡记录

进入对应游戏的记录页，点击「导入」选择已有文件。需要授权时，请本人在官方页面操作。合并前先核对游戏、账号和记录条数。换机前建议导出 **LACR 完整备份**。

| 游戏 | 支持的记录文件 |
| --- | --- |
| 原神 | UIGF 4.0–4.2、GIGF 2.2 / 3.0、LACR |
| 崩坏：星穹铁道 | UIGF 4.0–4.2、SRGF 1.0、LACR |
| 绝区零 | UIGF 4.0–4.2、LACR |
| 星布谷地、崩坏3 | LACR，目前仅支持导入本地文件 |

《原神》角色活动祈愿的两个卡池共用保底。点击「卡池明细 → 捕获明光（推定）」可查看下次小保底触发明光和获得当期 UP 的概率，以及平均还需几次小保底。记录未标明实际触发情况，历史标记和预测结合[官方规则](https://ys.mihoyo.com/main/m/news/detail/125326)与 [GGanalysis 社区模型](https://onebst.github.io/GGanalysis/games/genshin_impact/gacha_models.html)推算，仅供参考。

## 安装与更新

**Beta.0.5.0.63_F5AE011** · Windows x64 · 两种安装包功能相同，仅为当前用户安装。

| 安装包 | 适合的情况 | GitLab | GitHub |
| --- | --- | :---: | :---: |
| 标准版 · 9.5 MiB | 已安装完整 MiSans 或可联网按需下载字体 | [下载](https://gitlab.com/Lorandal/HoYoLacr/-/releases/Beta.0.5.0.63/downloads/HoYoLacr-0.5.0.63-x64-Setup.exe) | [下载](https://github.com/Lorandal/HoYoLacr/releases/download/Beta.0.5.0.63/HoYoLacr-0.5.0.63-x64-Setup.exe) |
| 内置字库版 · 45.4 MiB | 已含 MiSans，适合网络受限的电脑 | [下载](https://gitlab.com/Lorandal/HoYoLacr/-/releases/Beta.0.5.0.63/downloads/HoYoLacr-0.5.0.63-x64-Fonts-Setup.exe) | [下载](https://github.com/Lorandal/HoYoLacr/releases/download/Beta.0.5.0.63/HoYoLacr-0.5.0.63-x64-Fonts-Setup.exe) |

1. 首次安装时选择安装位置，确认完整路径后点「立即安装」。若缺少 .NET 10 桌面运行时或 WebView2，安装程序会询问是否从微软下载。
2. 启动器运行期间会定期检查更新，点击标题栏的「有新版本」可查看详情。也可以在「设置 → 启动器更新」检查更新，点击「安装并重启」后才会安装。默认使用 GitLab，另可选择 GitHub。若手动更新时没有找到旧版，请选择原来存放 `HOYO LACR+.exe` 的文件夹。识别到旧版后，安装按钮会变为「立即更新」。
3. 字体或图鉴加载失败时，可在同一页面重试。标准版会优先使用完整的本机 MiSans，按需从[小米官网](https://hyperos.mi.com/font/download)下载。下载失败时，可从同版内置字库安装包中校验并提取字体，无需运行该安装包。卸载启动器会保留游戏、账号资料、设置和抽卡记录。

## 开发与构建

需 Windows x64、PowerShell 7 和 .NET 10 SDK。先阅读[第三方组件和许可](THIRD-PARTY.md)。以下命令在仓库根目录运行。

```powershell
.\desktop\prepare-dependencies.ps1 -Download
.\desktop\build.ps1 -UseSharedRuntime -BuildDirectory .\build\app -OutputDirectory .\out
.\installer\build.ps1 -Launcher '.\out\HOYO LACR+.exe' -BuildDirectory .\build\installer -OutputDirectory .\dist
```

如需构建带字库的安装包，阅读 [MiSans 许可](desktop/Components/MiSans.LICENSE.txt)，从小米取得对应的原始 `MiSansVF.ttf` 和 `MiSansL3.otf` 放入 `assets`，在最后一条命令加上 `-WithFonts`。构建脚本会校验文件摘要。

自行构建的文件不含项目签名。项目发布使用 Beta 分支与同版本标签，`release.json` 存放签名清单，资源索引只含校验信息和公开来源。独立发行的分支应替换更新地址与公钥，另行管理自己的签名材料。

## 致谢与数据来源

感谢 [UIGF](https://uigf.org/zh/standards/UIGF.html) 提供记录交换标准，感谢 [Miuix Icons](https://github.com/compose-miuix-ui/miuix)、[Genshin FPS Unlocker](https://github.com/34736384/genshin-fps-unlock) 和 [PetitPlanet FPS Unlocker](https://github.com/AizawaHikaru233/PetitPlanet_fps_unlock) 等项目。组件版本、字体、图鉴来源与许可见[第三方组件与素材](THIRD-PARTY.md)。

## 隐私与许可

- HOYO LACR+ 由 Lorandal 独立开发，与米哈游及 HoYoverse 无隶属关系。账号会话和个人记录不随发行文件提供。启动器会请求公开图片资源，不会把账号或个人抽卡记录上传到更新源。
- 测试版使用项目自签名证书，Windows 可能提示“未知发布者”。应用内更新会检查清单签名、文件大小和 SHA-256，安装前再次核对文件与签名者。早期开发版自测曾收到系统监控告警，原因尚未查明。发行构建已移除内置自测程序。实际安装、覆盖升级和全部游戏的现场验证尚未完成。请保持系统防护开启。
- 本仓库中项目自有的代码与文档采用 [MIT + No Capture 1.1](LICENSE)（`LicenseRef-MITNC-1.1`）。这是一份源码可用许可，未获 OSI 开源认证。符合条件的使用者可商用，排除对象和再分发条件见[许可全文](LICENSE)。
- 游戏名称、商标、美术、字体及第三方代码与组件归各自权利人所有，按[各自许可](THIRD-PARTY.md)使用。
