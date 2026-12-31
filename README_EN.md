<h1 align="center">
  <img src="JiaoLongControl/Client/src/assets/app-icon.png" width="32" height="32" alt=""> LongCore
</h1>

<p align="center">
  <strong>Hardware controls for the MECHREVO Jiaolong 16 Pro (2023)</strong><br>
  Monitor CPU and GPU temperatures and load, switch performance modes, and set a separate curve for each fan.
</p>

<p align="center">
  <a href="https://github.com/Piracola/LongCore/releases">Download for Windows</a> ·
  <a href="docs/SUPPORTED_HARDWARE.md">Supported hardware</a> ·
  <a href="docs/KNOWN_ISSUES.md">Known issues</a> ·
  <a href="https://qm.qq.com/q/4ase4LoAJi">QQ group</a> ·
  <a href="README.md">简体中文</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-dark.png">
    <img src="docs/screenshots/overview-light.png" alt="Overview with CPU fan speed on the left, GPU fan speed on the right, temperatures in the middle and two minutes of temperature history below">
  </picture>
  <br><sub>Screenshots use simulated readings and example settings. If your installer has an older interface, <a href="#build-from-source">build the current version from source</a>.</sub>
</p>

## Install and open LongCore

The only tested configuration is the **Jiaolong 16 Pro with an MRID6 board, Ryzen 9 7945HX and RTX 4060 Laptop GPU**. LongCore writes directly to hardware. Incorrect settings can cause overheating, crashes or hardware damage. Check your [model and BIOS](docs/SUPPORTED_HARDWARE.md) and read the [disclaimer](docs/DISCLAIMER.md) before use.

On **Windows 10 or 11 x64**, download `LongCore-<version>_Setup.exe` from [Releases](https://github.com/Piracola/LongCore/releases) and approve the administrator prompt. LongCore requires the .NET 10 Desktop Runtime and Microsoft Edge WebView2 Runtime. Closing the window leaves LongCore in the system tray. Double-click the tray icon to reopen it or right-click and choose **退出** to quit.

Start on **Overview (概览)**. Blue marks the CPU and orange marks the GPU. Choose Office (办公), Gaming (游戏) or Beast (狂飙), then check the firmware mode (固件档位) at the top right. Custom (自定义) applies the power settings saved on the CPU page, including any nonzero all-core Curve Optimizer offset.

## Adjust fan speed

Fan curves work in all three firmware modes. On Overview, select **编辑风扇曲线** and choose the CPU or GPU curve. The horizontal axis shows temperature and the vertical axis shows target RPM. Drag a point to change the speed or focus it and press Enter to type a value. Edits save automatically.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/fan-curve-dark.png">
    <img src="docs/screenshots/fan-curve-light.png" alt="CPU fan curve with in-app control and the noise cap switched off. The laptop’s embedded controller still manages the fans.">
  </picture>
</p>

The header above reads **EC 自动温控**. The laptop’s embedded controller (EC) still manages the fans. Turn on **应用内曲线** to let LongCore use your curves. Fans speed up quickly as temperatures rise and slow down gradually as they fall.

The noise cap (**噪音封顶**) enables in-app fan curves and custom power settings, then limits both fans’ maximum RPM. The CPU slows down at the temperature limit, which can reduce frame rates. Selecting a firmware preset turns off the active cap. If **启动时自动应用** is on, LongCore restores the cap at the next launch.

**恢复默认曲线** only resets the two curves. To return control to the laptop, select **交还 EC 温控** and confirm. This stops in-app fan control, turns off the noise cap and prevents LongCore from restoring the cap at startup.

## Check what took effect

On Overview, open **功能明细与还原** (details and restore), click **重新读取** to refresh, then check **只看需核对项** to see what needs attention. In this example, the saved CPU frequency limit is 5000 MHz but Windows still reports a limit of 5400 MHz.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/feature-details-dark.png">
    <img src="docs/screenshots/feature-details-light.png" alt="Two CPU settings need attention, the maximum frequency and the boost restriction. The batch restore button still shows four items.">
  </picture>
</p>

A saved value (已保存) records your preference. If a command was accepted but the result could not be verified, LongCore shows 生效未确认. A dash (—) means no reading is available.

Use **还原** on a row to restore that item. **Filters only change what you see.** In the screenshot, two rows are visible and batch restore (批量还原) still covers four items. Review the list of affected and skipped items before confirming.

## Other controls

| Screenshot | Controls | How to apply it |
| --- | --- | --- |
| [CPU](docs/screenshots/cpu-light.png) | Sustained power (SPL), short-term power (SPPT), temperature and frequency limits | Select 应用 CPU 设置 for custom power or 跟随固件档位 to resume firmware control. |
| [GPU](docs/screenshots/gpu-dark.png) | Core and memory clock locks | Select 应用 GPU 设置 and check the live clocks. Select 解除锁频 to remove the locks. |
| [SMU](docs/screenshots/smu-light.png) | Ryzen Curve Optimizer offsets for all cores or individual cores, temperature, power and current limits | Install PawnIO via 系统 → 外观与硬件 → 打开 PawnIO 官网 and restart LongCore. Apply each group separately. |
| [System (系统)](docs/screenshots/settings-dark.png) | Theme, lid logo light, graphics output, Fn key and Windows power plan integration | The 独显直连 switch shows the requested graphics mode. Restart the computer for the change to take effect. |

Under **系统 → 启动与自动应用**, 开机自启 starts LongCore at Windows sign-in. You can separately choose whether to apply fan curves, CPU settings, GPU clock locks and the all-core offset at launch.

Use **风扇与过温保护** to tune fan response. Thermal protection temporarily disables CPU boost and leaves the fan policy in place. With custom power active, it also lowers the CPU temperature limit to the recovery threshold if the limit exceeds that threshold.

For troubleshooting, open **系统 → 日志**, select 详细 and enable 记录硬件读数 to log each hardware reading. Turn this off afterwards to keep log files small.

## Build from source

Install the .NET 10 SDK and the [Node.js version specified in .nvmrc](JiaoLongControl/Client/.nvmrc) on Windows x64. Run these commands from the repository root in PowerShell.

```powershell
.\build.ps1 -Full       # Build the frontend, publish the desktop app and run protocol tests
.\build.ps1 -Installer  # Optional packaging step using the existing build. Requires Inno Setup 6
```

The app is at `bin\publish\LongCore.exe` and the installer goes to `installer\Output\`. For [Vue frontend](JiaoLongControl/Client/) development, run `npm ci` and `npm run dev` in `JiaoLongControl/Client`. The [WPF host](JiaoLongControl/Server/) provides hardware access through WebView2.

[Development guide](AGENTS.md) · [UI guidelines](DESIGN.md) · [Hardware protocols and test data](research/docs/00_索引.md) (in Chinese)

LongCore is an independent community fork of [JiaolongControl](https://github.com/GaoXanSheng/JiaolongControl) with its own releases starting at 0.1.0. It has no affiliation with MECHREVO. The source is licensed under [MIT](LICENSE.md) © 2025 GaoXanSheng. Third-party drivers and binaries belong to their respective owners.
