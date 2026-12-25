using System.Threading;
using System.Timers;
using JiaoLongControl.Server.Interop;
using log4net;

namespace JiaoLongControl.Server.Core.Services;

/// <summary>
/// 过温看门狗(硬件安全架构 L3)。
///
/// 设计要点 —— **只降功耗, 不动风扇**(机主 2026-12-25 决定: 不拉风扇转速, 只允许限制功耗来
/// 降低温度, 不要让噪声打扰)。因此本看门狗:
///   触发 → 关闭睿频 + 把 EC 温度墙下调到 Safety.ThermalWatchdogReleaseC;
///           **不写任何风扇寄存器、不碰 0xB20 手动掩码、不撤销噪音封顶、不交还 EC**;
///   回落 → 恢复触发前记下的睿频状态与温度墙。
/// 风扇完全留给"应用内曲线 + 噪音封顶"或 EC 自动温控, 本类不再是风扇控制者。
///
/// 阈值默认 98℃ 持续 10s(比常见的 95℃ 更不容易在高负载时误触发),
/// 回落 92℃ 持续 30s 后释放。全部阈值可在 config.yaml 的 Safety 节调整。
/// </summary>
public static class ThermalWatchdog
{
    private static readonly ILog Logger = LogManager.GetLogger(typeof(ThermalWatchdog));
    private static readonly object Lock = new();

    // 与 System.Threading.Timer 重名, 此处显式限定
    private static System.Timers.Timer? _timer;
    private static bool _started;
    private static bool _engaged;
    private static double _highSeconds;
    private static double _lowSeconds;

    /// <summary>上一拍是否还在跑(AutoReset 定时器会在回调未返回时继续投递)。</summary>
    private static int _ticking;

    // 触发前记下的功耗状态, 释放时原样恢复。
    /// <summary>触发前的睿频模式原值(PERFBOOSTMODE: 0=关 1=高效 2=激进); null = 当时读不到。</summary>
    private static (uint ac, uint dc)? _prevTurbo;
    private static bool _prevCustomOpen;
    private static byte _prevTempWall;
    /// <summary>介入时是否真的把温度墙下调成功了(没下调成功就不要在释放时"恢复")。</summary>
    private static bool _wallLowered;

    private const int PollIntervalMs = 2000;

    /// <summary>看门狗当前是否已介入(只降功耗, 不接管风扇)。</summary>
    public static bool IsEngaged
    {
        get { lock (Lock) return _engaged; }
    }

    public static void Start()
    {
        lock (Lock)
        {
            if (_started)
                return;
            _started = true;
            _timer = new System.Timers.Timer(PollIntervalMs)
            {
                AutoReset = true,
            };
            _timer.Elapsed += (_, _) => Tick();
            _timer.Start();
        }

        Logger.Info($"过温看门狗已启动(轮询 {PollIntervalMs}ms, 只降功耗、不动风扇)");
    }

    public static void Stop()
    {
        lock (Lock)
        {
            _timer?.Stop();
            _timer?.Dispose();
            _timer = null;
            _started = false;
        }
    }

    private static void Tick()
    {
        // 上一拍还没结束就跳过: AutoReset 定时器会在回调未返回时继续投递,
        // WMI 卡住时会把线程池线程堆在锁上, 连 Stop() 都抢不到锁。
        if (Interlocked.Exchange(ref _ticking, 1) != 0)
            return;

        try
        {
            var safety = Bridge.Instance.Config?.Safety;
            if (safety == null)
                return;

            // 温度读取放在锁外: 它是一次阻塞的 WMI 调用, 持锁读会连带卡住 Stop()。
            var temp = safety.ThermalWatchdogEnabled ? ReadCpuTempC() : null;

            var engage = false;
            var release = false;
            string reason = "";

            lock (Lock)
            {
                if (!safety.ThermalWatchdogEnabled)
                {
                    // 用户关闭看门狗时必须释放, 否则功耗会一直停在保守值
                    if (_engaged)
                    {
                        release = true;
                        reason = "看门狗已被用户关闭";
                    }
                    _highSeconds = 0;
                    _lowSeconds = 0;
                }
                else if (temp.HasValue)
                {
                    if (!_engaged)
                    {
                        _highSeconds = temp.Value >= safety.ThermalWatchdogTempC
                            ? _highSeconds + PollIntervalMs / 1000.0
                            : 0;

                        if (_highSeconds >= Math.Max(1, safety.ThermalWatchdogSustainS))
                        {
                            engage = true;
                            _highSeconds = 0;
                            reason = $"CPU {temp.Value:F0}℃ ≥ {safety.ThermalWatchdogTempC}℃ 已持续 {safety.ThermalWatchdogSustainS}s";
                        }
                    }
                    else
                    {
                        _lowSeconds = temp.Value <= safety.ThermalWatchdogReleaseC
                            ? _lowSeconds + PollIntervalMs / 1000.0
                            : 0;

                        if (_lowSeconds >= Math.Max(1, safety.ThermalWatchdogReleaseS))
                        {
                            release = true;
                            _lowSeconds = 0;
                            reason = $"温度已回落至 {temp.Value:F0}℃ 并持续 {safety.ThermalWatchdogReleaseS}s";
                        }
                    }
                }
            }

            if (engage)
                Engage(reason);
            else if (release)
                Release(reason);
        }
        catch (Exception ex)
        {
            Logger.Warn("过温看门狗轮询异常: " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    /// <summary>
    /// 过温介入: **只降功耗, 不动风扇**。
    /// 不写风扇寄存器、不碰 0xB20、不撤销噪音封顶、不交还 EC —— 风扇控制权始终留在
    /// 应用内曲线/封顶或 EC 自动手里。降功耗用两个不需要凭空发明数值的手段:
    /// 关闭睿频; 若命令 23 本来就开着, 再把 EC 温度墙下调到 Safety.ThermalWatchdogReleaseC。
    /// 命令 23 没开时**不为了降功耗去打开它** —— 关 23 会把固件档位退回进入自定义前那一档,
    /// 那是已知的副作用, 不该由看门狗触发。
    /// </summary>
    private static void Engage(string reason)
    {
        try
        {
            var bridge = Bridge.Instance;

            // 记下触发前的睿频模式原值: 释放时按侧原样恢复。直接调 EnableTurbo 会把两侧
            // 一律写成 2, 把"AC 开 / 电池关"或"高效(1)"悄悄改掉。
            (uint ac, uint dc)? prevTurbo = null;
            if (bridge.Power.TryGetTurboModes(out var acMode, out var dcMode))
                prevTurbo = (acMode, dcMode);

            // 两个写入的结果都必须检查: 旧实现丢弃返回值并直接记"睿频已关闭",
            // powercfg 失败时整个过温期间既不重试也不报警。
            var turboOff = bridge.Power.DisableTurbo();
            var turboLanded = turboOff.Success;
            if (!turboLanded)
                Logger.Error($"过温看门狗: 关睿频失败({turboOff.Message})");

            var customOpen = bridge.CPU.GetCustomMode().Data is true;
            byte prevWall = 0;
            byte safeWall = 0;
            var wallLanded = false;
            if (customOpen)
            {
                var fan = bridge.Config.Fan;
                prevWall = (byte)(fan.CeilingEnabled ? fan.CeilingTempWallC : bridge.Config.Cpu.Custom.CpuTempWall);
                safeWall = (byte)Math.Min(prevWall, bridge.Config.Safety.ThermalWatchdogReleaseC);
                if (safeWall < prevWall)
                {
                    var wall = bridge.CPU.SetCPUTempWall(safeWall);
                    wallLanded = wall.Success;
                    if (!wallLanded)
                        Logger.Error($"过温看门狗: EC 温度墙下调失败({wall.Message}), 墙仍为 {prevWall}℃");
                }
            }

            // 一件降功耗手段都没落地就不算介入: 下一轮重新累计再试, 而不是记一个假的"已介入"。
            if (!turboLanded && !wallLanded)
            {
                Logger.Error($"过温看门狗介入失败(没有任何降功耗手段落地, 下一轮重试): {reason}");
                return;
            }

            lock (Lock)
            {
                _prevTurbo = prevTurbo;
                _prevCustomOpen = customOpen;
                _prevTempWall = prevWall;
                _wallLowered = wallLanded;
                _engaged = true;
            }

            Logger.Warn($"过温看门狗已介入(只降功耗, 不动风扇): {reason} → " +
                        (turboLanded ? "睿频已关闭" : "睿频未关闭(写入失败)") +
                        (wallLanded ? $", EC 温度墙下调至 {safeWall}℃"
                            : customOpen ? $"（温度墙仍为 {prevWall}℃）" : "（命令 23 未开, 未改温度墙）"));
            bridge.NotifyWeb("{\"type\":\"thermal-watchdog\",\"engaged\":true}");
        }
        catch (Exception ex)
        {
            Logger.Error("过温看门狗介入异常: " + ex.Message, ex);
        }
    }

    /// <summary>回落释放: 恢复触发前记下的功耗状态。风扇与噪音封顶一律不动。</summary>
    private static void Release(string reason)
    {
        try
        {
            var bridge = Bridge.Instance;

            bool customOpen;
            byte prevWall;
            bool wallLowered;
            (uint ac, uint dc)? prevTurbo;
            lock (Lock)
            {
                customOpen = _prevCustomOpen;
                prevWall = _prevTempWall;
                wallLowered = _wallLowered;
                prevTurbo = _prevTurbo;
            }

            // 只有介入时真的下调过温度墙才需要恢复; 命令 23 中途被关掉时写回温度墙会被 EC 拒绝。
            if (customOpen && wallLowered && prevWall > 0)
            {
                var wall = bridge.CPU.SetCPUTempWall(prevWall);
                if (!wall.Success)
                    Logger.Error($"过温看门狗释放: 温度墙未恢复原值({wall.Message}), 可能仍停在介入时的保守值");
            }

            if (prevTurbo is { } modes)
            {
                // 按侧恢复原值。读不到原值时**不动睿频** —— 宁可让功耗停在保守值并报警,
                // 也不把用户原本关着的睿频打开。
                var restored = bridge.Power.SetTurboModes(modes.ac, modes.dc);
                if (!restored.Success)
                    Logger.Error($"过温看门狗释放: 睿频未恢复原值({restored.Message}), 可能仍为关闭状态");
            }
            else
            {
                Logger.Warn("过温看门狗释放: 触发时没读到睿频原值, 本次不改动睿频(它可能仍停在关闭状态)");
            }

            lock (Lock) _engaged = false;

            Logger.Info($"过温看门狗已释放(功耗恢复原值, 风扇与噪音封顶未被改动): {reason}");
            bridge.NotifyWeb("{\"type\":\"thermal-watchdog\",\"engaged\":false}");
        }
        catch (Exception ex)
        {
            Logger.Error("过温看门狗释放异常(功耗可能仍停在保守值!): " + ex.Message, ex);
        }
    }

    /// <summary>读取 CPU 温度(℃); 读取失败或明显异常返回 null, 不参与判定。</summary>
    private static double? ReadCpuTempC()
    {
        try
        {
            var res = Bridge.Instance.CPU.GetCPUThermometer();
            if (!res.Success || res.Data == null)
                return null;

            var v = Convert.ToDouble(res.Data);
            // 0 与 >120 均非可信读数(WMI 失败时会回落到 byte.MaxValue=255)
            if (v <= 0 || v > 120)
                return null;

            return v;
        }
        catch
        {
            return null;
        }
    }
}
