using JiaoLongControl.Server.Core.Controllers;
using JiaoLongControl.Server.Interop;

namespace JiaoLongControl.Server.Core.Utils;

public class SelfStart
{
    private static readonly log4net.ILog Logger =
        log4net.LogManager.GetLogger(typeof(SelfStart));

    public SelfStart(bool isResume = false)
    {
        var bridge = Bridge.Instance;
        // 一致性修正必须读 ceiling 之前跑: 有一条移除路径(看板「移除」)不是曲线页那份实现,
        // 可能只把 Fan.Enabled 置 false 而留下封顶。矛盾配置会让下面 ceiling 分支把曲线
        // 重新拉起来 —— 用户"明明交还了, 开机自己又回来"就是这么来的。
        var (staleHandoff, applySavedCeiling) = StartupCeilingPolicy.Evaluate(
            isResume,
            bridge.Config.Fan.CeilingEnabled,
            bridge.Config.Fan.Enabled,
            bridge.Config.Fan.CeilingAutoApplyOnBoot);
        if (staleHandoff)
            AutoFanControl.ClearStaleCeilingOnBoot();

        // 噪音封顶在两处都需要额外拉起:
        //   · 曲线服务 —— 上限是控制循环执行的, 没人在写转速就没有上限可言;
        //   · CPU 自定义功耗子状态 —— 温度墙就住在这里面。
        // 即使"开机自启"没勾, 只要封顶开着也得拉起, 否则用户配的封顶在重启后静默失效,
        // 而他看到的是"设置还在"。
        var ceiling = bridge.Config.Fan.CeilingEnabled;
        var appliedFromBootProfile = false;
        // 正常退出会交还 EC 并清掉 CeilingEnabled，但用户勾选的“启动时自动应用”意愿和
        // 参数仍在。只在进程新启动时按记录重做完整封顶事务（内部先温度墙、后风扇）；
        // 睡眠恢复不重放这份自动应用意愿，避免用户刚关掉封顶、睡一下又被重新打开。
        if (applySavedCeiling)
        {
            var fan = bridge.Config.Fan;
            var applied = bridge.AutoFan.SetNoiseCeiling(true, fan.RpmCap, fan.CeilingTempWallC);
            appliedFromBootProfile = applied.Success && bridge.Config.Fan.CeilingEnabled;
            if (!appliedFromBootProfile)
                Logger.Warn($"开机自动应用噪音封顶未成功: {applied.Message}" +
                            $"（封顶仍为开={bridge.Config.Fan.CeilingEnabled}）");
            ceiling = bridge.Config.Fan.CeilingEnabled;
        }
        // 封顶开启时顺序必须反过来: 先把温度墙(降频)落地, 再让曲线服务开始写转速。
        // Fan() 一启动, 控制循环第一拍就直写转速 —— 先起风扇就有了"风扇已被压住、
        // 降频还没到"的窗口, 与 SetNoiseCeiling 里刻意排的顺序自相矛盾。
        if (ceiling)
        {
            // 自动应用那条路已经由 SetNoiseCeiling 完成整套事务与启动服务，不能重复下发。
            if (!appliedFromBootProfile)
            {
                CPU();
                Fan();
            }
        }
        else
        {
            if (bridge.Config.App.BootAdvancedFanControlSystem) Fan();
            if (bridge.Config.App.BootAdvancedCPUSystem) CPU();
        }
        if (bridge.Config.App.BootAdvancedGPUSystem) GPU();
        if (bridge.Config.App.BootSetRyzenSumCurveOptimizerAll)
            WarnIfFailed(
                "Ryzen SMU 曲线优化器",
                bridge.RyzenSmu.SetCurveOptimizerAll(bridge.Config.Smu.CurveOptimizerAll));
    }

    /// <summary>
    /// 开机恢复阶段的写入失败一律 WARN: 这条路径没有界面, 失败时用户看到的仍是"设置都在",
    /// 只能靠日志发现"其实没写进去"。
    /// </summary>
    private static void WarnIfFailed(string what, CommandResult result)
    {
        if (!result.Success)
            Logger.Warn($"开机恢复{what}失败: {result.Message}");
    }

    /// <summary>
    /// 应用内风扇曲线接管。两个条件都满足才启动:
    ///   · BootAdvancedFanControlSystem —— 开机自启意图;
    ///   · Fan.Enabled —— 用户在曲线页保留的总开关(关掉服务会置 false, 避免下次开机被强行拉起)。
    /// 与上游的关键差别: 曲线接管不再限定"自定义档位"。
    /// 固件三档(办公/游戏/狂飙)的 EC 温控表在低负载区压得极低、临近温度墙才跳变,
    /// 表现为"平时很静、95℃ 才猛拉"; 要让风扇随温度平缓跟随, 必须由应用接管。
    /// 接管后 EC 自身温控曲线会被 0xB20 手动掩码绕开, 兜底仅剩 ThermalWatchdog(默认 98℃/10s,
    /// 只降功耗: 关睿频 + 下调温度墙, **不拉风扇转速**) 与 EcGuard(崩溃后恢复自动模式), 二者均默认开启。
    /// </summary>
    private void Fan()
    {
        var bridge = Bridge.Instance;
        if (!bridge.Config.Fan.Enabled)
            return;
        var started = bridge.AutoFan.Start();
        if (!started.Success)
            Logger.Warn($"开机拉起风扇曲线服务失败: {started.Message}");
    }

    private void CPU()
    {
        var bridge = Bridge.Instance;
        var cpu = bridge.Config.Cpu.Custom;
        // 噪音封顶开着时, 温度墙以封顶值为准: SetNoiseCeiling 启用时写进 EC 的正是它。
        // 开机若按 Cpu.CpuTempWall 恢复, 就会把墙悄悄抬回 95℃ —— 封顶只剩噪音、没有降频,
        // 而界面还显示一切正常。这是本条最容易出错的地方。
        var tempWall = bridge.Config.Fan.CeilingEnabled
            ? bridge.Config.Fan.CeilingTempWallC
            : cpu.CpuTempWall;
        // 必须先打开自定义功耗子状态(命令 23 = OpenState), 否则下面三个写入会被 EC 拒绝。
        // 官方 SetSP_CustomMode 把 SPL/SPPT/温度墙 的写入严格包在 if (m == OpenState) 内。
        var opened = bridge.CPU.SetCustomMode(true).Success;
        if (!opened)
            Logger.Warn("开机恢复 CPU 自定义功耗失败: 命令 23 未能打开, 后续 SPL/SPPT/温度墙写入会被 EC 拒绝");
        WarnIfFailed("长时功耗 SPL", bridge.CPU.SetCpuLongPower(cpu.CpuLongPower));
        WarnIfFailed("短时功耗 SPPT", bridge.CPU.SetCpuShortPower(cpu.CpuShortPower));
        var wall = bridge.CPU.SetCPUTempWall((byte)tempWall);
        var wallOk = wall.Success;
        if (!wallOk)
            Logger.Warn($"开机恢复 CPU 温度墙失败({tempWall}℃): {wall.Message}");
        WarnIfFailed("最大频率上限", bridge.Power.SetCPUMaxFrequency(cpu.CpuMaxFrequency));
        WarnIfFailed(
            cpu.CpuTurbo ? "开启睿频" : "关闭睿频",
            cpu.CpuTurbo ? bridge.Power.EnableTurbo() : bridge.Power.DisableTurbo());

        if (bridge.Config.Fan.CeilingEnabled)
        {
            // Applied 的含义是"本进程确实把温度墙下发成功了"。无条件置 true 会让前端在
            // 温度墙其实没写进去时照样显示「生效中」—— 那正是这个字段要防的假绿。
            var applied = opened && wallOk;
            AutoFanControl.MarkCeilingApplied(applied);
            if (!applied)
                AutoFanControl.WarnCeilingNotAppliedOnBoot(tempWall, opened);
            // MarkCeilingApplied 在后台线程里改的是内存状态；通知前端重读，
            // 否则界面若先一步读取过，会把「未确认」一直挂到切页。
            bridge.NotifyWeb("{\"type\":\"noise-ceiling\",\"enabled\":true}");
        }
    }

    private void GPU()
    {
        var bridge = Bridge.Instance;
        var gpu = bridge.Config.Gpu;
        WarnIfFailed("GPU 核心频率锁定", bridge.NvidiaGpu.LockGpuClock(gpu.GpuClock));
        WarnIfFailed("GPU 显存频率锁定", bridge.NvidiaGpu.LockMemoryClock(gpu.MemoryClock));
        // bridge.NvidiaGpu.SetPowerLimit(gpu.PowerLimit);
        // if (gpu.CoreClockOffset != 0 || gpu.MemoryClockOffset != 0)
            // bridge.NvidiaGpu.ApplyClockOffsets(gpu.CoreClockOffset, gpu.MemoryClockOffset);
        // if (gpu.VoltageBoostPercent > 0)
            // bridge.NvidiaGpu.SetVoltageBoostPercent(gpu.VoltageBoostPercent);
    }
}
