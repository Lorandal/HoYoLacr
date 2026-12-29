# HOYO LACR+

Windows x64 国服游戏启动器。管理本地游戏、查看版本活动、抽卡记录、兑换码和截图。

**Beta 0.5.0.52** · [GitLab 下载](https://gitlab.com/Lorandal/HoYoLacr/-/releases/Beta.0.5.0.52) · [GitHub 下载](https://github.com/Lorandal/HoYoLacr/releases/tag/Beta.0.5.0.52)

## 安装与使用

通常下载 `HoYoLacr-0.5.0.52-x64-Setup.exe` 即可。网络受限时可选 `HoYoLacr-0.5.0.52-x64-Fonts-Setup.exe`，内含应用使用的两份原版 MiSans 字体，安装后无需联网获取字库。两者均安装到当前 Windows 账户，安装时会检查 .NET Desktop Runtime 10 与 WebView2，缺少时会提示从微软获取。

- 打开后选中游戏。未识别到安装位置时可直接选择已有目录。
- 首次启动即可操作。应用从 GitLab 获取签名资源清单，GitHub 备用。精简安装包首次联网时会从[小米官网](https://hyperos.mi.com/font/download)加载完整 MiSans VF、MiSans L3，合计约 26.4 MB。如果地址失效，会自动获取同版带字库的安装包，验证签名和内容，只读取这两份字体，无需再次安装。英文与数字使用随附的 Inter。离线可先用系统中文字体。
- 图鉴按需加载，图片保存在本地。公开数据源还没有收录的新物品会先显示占位图。联网恢复后可在「设置 → 启动器更新」重试资源准备。
- 启动时自动检查更新，发现新版本时头像右上角显示红点。可在「设置 → 启动器更新」切换来源、下载或取消更新。只有主动选择「安装并重启」才会打开更新安装程序。
- 在当前游戏的兑换码面板点击即可复制。停留在可见的游戏首页、活动页或兑换码面板时，每 15 分钟自动检查一次，也可手动刷新。新码和确认在 24 小时内到期的兑换码会有红点提示。英文统一大写显示，点击复制保留原码。到期时间按北京时间显示，只提供有效日期的以该日末秒为准，未提供时间的显示 `-`。过期记录置灰并排在末尾。游戏内领取须自行确认。
- 部分功能需要本人在官方页面完成授权。打开抽卡页的「导入」可查看该游戏可用的方式。星布谷地和崩坏3当前仅支持相应的本地文件方式。

## 测试版说明

这是非官方测试版。签名由项目自签证书生成，Windows 可能显示未知发布者。应用内更新核对固定公钥、清单签名、文件长度和 SHA-256，安装前再次核对文件和签名者。请保持系统防护开启。遇到拦截请停止使用，勿添加排除项。

第三方增强组件默认关闭。早期开发版自测曾收到系统监控告警，具体触发行为尚未查明。此发行构建已剔除内置自测程序。当前未完成真实安装、覆盖升级与全部游戏的现场验证。请在启用可选功能前了解游戏服务条款及第三方组件的使用风险。

账号会话与个人记录不随发行文件提供。图片请求使用公开素材链接，账号与个人抽卡记录不会上传到更新源。公开仓库不提供便携版或签名私钥。

## 从源码构建

需 Windows x64、PowerShell 7 和 .NET 10 SDK。先阅读[第三方组件和许可](THIRD-PARTY.md)。以下命令在仓库根目录运行。

```powershell
.\desktop\prepare-dependencies.ps1 -Download
.\desktop\build.ps1 -UseSharedRuntime -BuildDirectory .\build\app -OutputDirectory .\out
.\installer\build.ps1 -Launcher '.\out\HOYO LACR+.exe' -BuildDirectory .\build\installer -OutputDirectory .\dist
```

如需构建带字库的安装包，阅读 [MiSans 许可](desktop/Components/MiSans.LICENSE.txt)，从小米取得对应的原始 `MiSansVF.ttf` 和 `MiSansL3.otf` 放入 `assets`，在最后一条命令加上 `-WithFonts`。构建脚本会校验文件摘要。

自行构建的文件不含项目签名。项目发布使用 Beta 分支与同版本标签，`release.json` 存放签名清单，资源索引只含校验信息和公开来源。独立发行的分支应替换更新地址与公钥，另行管理自己的签名材料。

项目与游戏官方没有隶属关系。游戏素材、字体和第三方组件的权利归各自权利人所有。
