<h1 align="center">
  <img src="JiaoLongControl/Client/src/assets/app-icon.png" width="32" height="32" alt=""> LongCore
</h1>

<p align="center">
  <strong>机械革命蛟龙 16 Pro（2023）硬件控制中心</strong><br>
  查看 CPU 和 GPU 的温度与负载，切换性能模式，分别设置两路风扇的调速曲线。
</p>

<p align="center">
  <a href="https://github.com/Piracola/LongCore/releases">下载安装包</a> ·
  <a href="docs/SUPPORTED_HARDWARE.md">支持机型</a> ·
  <a href="docs/KNOWN_ISSUES.md">已知问题</a> ·
  <a href="https://qm.qq.com/q/4ase4LoAJi">QQ 群反馈</a> ·
  <a href="README_EN.md">English</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-dark.png">
    <img src="docs/screenshots/overview-light.png" alt="LongCore 概览，左侧为 CPU 风扇，右侧为 GPU 风扇，中间显示温度，下方显示最近两分钟的温度变化">
  </picture>
  <br><sub>截图使用模拟数据，参数仅作演示。若安装包的界面较旧，可<a href="#从源码构建">从源码构建当前版本</a>。</sub>
</p>

## 安装与首次启动

目前仅实测过搭载 **Ryzen 9 7945HX 和 RTX 4060 Laptop** 的蛟龙 16 Pro（2023，主板型号 MRID6）。LongCore 会直接修改硬件参数，设置不当可能导致过热、死机或硬件损坏。使用前请核对[机型与 BIOS](docs/SUPPORTED_HARDWARE.md)，阅读[免责声明](docs/DISCLAIMER.md)。

在 **Windows 10/11 x64** 上，从 [Releases](https://github.com/Piracola/LongCore/releases) 下载 `LongCore-版本号_Setup.exe`，按提示授予管理员权限。运行需要 .NET 10 桌面运行时和 Microsoft Edge WebView2 运行时。关闭窗口后，LongCore 会留在系统托盘。双击图标可重新打开，右键选择「退出」可结束程序。

打开「概览」查看风扇转速和温度历史，蓝色代表 CPU，橙色代表 GPU。选择**办公、游戏或狂飙**后，在右上角查看「固件档位」确认结果。「自定义」会应用 CPU 页保存的功耗参数。如果全核曲线偏移（CO）不为零，也会一并应用。

## 调整风扇转速

三个固件档位都能使用风扇曲线，无需先选「自定义」。在「概览」点「编辑风扇曲线」，选「CPU 曲线」或「GPU 曲线」。横轴是温度，纵轴是目标转速。拖动节点调整转速，选中节点后按回车可输入具体数值。修改会自动保存。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/fan-curve-dark.png">
    <img src="docs/screenshots/fan-curve-light.png" alt="风扇曲线页已选中 CPU 曲线，右侧的应用内曲线和噪音封顶均已关闭，当前由 EC 自动温控">
  </picture>
</p>

图中显示「EC 自动温控」，风扇仍由电脑内置的控制器（EC）管理。开启**应用内曲线**后，LongCore 会按曲线调速。风扇在升温时迅速提速，降温后逐步减速，减少转速波动。

**噪音封顶**会启用应用内曲线和自定义功耗，限制两路风扇的最高转速。CPU 达到温度上限时会降频，游戏帧率可能下降。切回办公、游戏或狂飙会关闭本次封顶。若开启了「启动时自动应用」，下次启动 LongCore 时会恢复封顶。

**恢复默认曲线**只重置 CPU 和 GPU 两条曲线。要让电脑重新管理风扇，请点**交还 EC 温控**并确认。这会停止应用内曲线、关闭噪音封顶，并取消封顶的「启动时自动应用」。

## 核对设置是否生效

在「概览」打开**功能明细与还原**，点击「重新读取」，勾选「只看需核对项」。下图中，CPU 最大频率设为 5000 MHz，系统读回的上限仍是 5400 MHz，因此标为「设置与实测不一致」。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/feature-details-dark.png">
    <img src="docs/screenshots/feature-details-light.png" alt="功能明细按 CPU 筛选，最大频率和睿频限制两项需要核对，批量还原按钮仍显示 4 项">
  </picture>
</p>

「已保存」表示 LongCore 记住了设置。「生效未确认」表示命令已被接受，但还无法确认硬件是否采用了新值。实测值为「—」时，表示没有可用读数。

要撤销某一项，点该行的「还原」。**筛选只改变显示内容**。上图只列出两项，「批量还原」仍会处理四项。确认前请检查还原清单和跳过原因。

## 其他设置

| 页面截图 | 可调整的设置 | 如何应用 |
| --- | --- | --- |
| [CPU](docs/screenshots/cpu-light.png) | 长时功耗（SPL）、短时功耗（SPPT）、温度上限和最大频率 | 点「应用 CPU 设置」启用自定义功耗。选「跟随固件档位」可退出 |
| [GPU](docs/screenshots/gpu-dark.png) | 核心频率和显存频率 | 点「应用 GPU 设置」后查看实时读数。用「解除锁频」取消限制 |
| [SMU](docs/screenshots/smu-light.png) | Ryzen 全核或逐核曲线偏移，以及温度、功耗和电流上限 | 先在「系统」的「外观与硬件」中点「打开 PawnIO 官网」。安装驱动并重启 LongCore 后，按组应用参数 |
| [系统](docs/screenshots/settings-dark.png) | 主题（白色、深灰、跟随系统）、顶盖 Logo 灯、独显直连、Fn 切档和 Windows 电源计划联动 | 独显直连开关显示请求的模式，重启电脑后生效 |

在「系统」的**启动与自动应用**中，「开机自启」决定登录 Windows 时是否运行 LongCore。可分别选择启动时应用风扇曲线、CPU 参数、GPU 锁频和全核曲线偏移。

在**风扇与过温保护**中可调整风扇响应速度。过温保护触发时，LongCore 会暂时关闭睿频，风扇仍按原策略运行。使用自定义功耗时，若 CPU 温度上限高于保护恢复温度，LongCore 还会把上限临时降到恢复温度。

排查问题时，可在「系统」的「日志」中把记录级别调到「详细」，再开启「记录硬件读数」。逐次记录会显著增大日志，排查后请关闭。

## 从源码构建

在 Windows x64 上安装 .NET 10 SDK 和 [项目指定的 Node.js 版本](JiaoLongControl/Client/.nvmrc)，然后在仓库根目录用 PowerShell 运行以下命令。

```powershell
.\build.ps1 -Full       # 构建前端、发布桌面应用并运行协议测试
.\build.ps1 -Installer  # 可选，用已有构建产物打包，需 Inno Setup 6
```

程序位于 `bin\publish\LongCore.exe`，安装包位于 `installer\Output\`。开发 Vue 前端时，在 [`JiaoLongControl/Client`](JiaoLongControl/Client/) 目录运行 `npm ci` 和 `npm run dev`。硬件读写由 [WPF 宿主](JiaoLongControl/Server/)通过 WebView2 提供。

[开发约定](AGENTS.md) · [界面规范](DESIGN.md) · [硬件协议与实测记录](research/docs/00_索引.md)

LongCore 是 [JiaolongControl](https://github.com/GaoXanSheng/JiaolongControl) 的独立社区分支，从 0.1.0 起独立发布，与机械革命无隶属关系。源码采用 [MIT 许可证](LICENSE.md)（© 2025 GaoXanSheng），第三方驱动及二进制文件归各自权利人所有。
