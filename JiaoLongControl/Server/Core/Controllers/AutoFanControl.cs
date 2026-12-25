using System.Runtime.InteropServices;
using System.Text;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Utils;
using JiaoLongControl.Server.Interop;
using log4net;

namespace JiaoLongControl.Server.Core.Controllers;

public enum FanType
{
    CPU,
    GPU
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public class AutoFanControl : IDisposable
{
    private volatile bool _isRunning;

    /// <summary>上一次控制循环的时间戳(TickCount64), 用于把滤波时间常数换算成实际的采样间隔。</summary>
    private long _lastLoopTickMs;

    /// <summary>
    /// 上一拍的风扇配置指纹。变化 = 用户在曲线页/设置页改了控制律用到的东西,
    /// 当拍就要按新配置重算一次(见 ProcessAndApplyFanSpeed 的 configChanged 分支)。
    /// </summary>
    private string _lastFanConfigFingerprint = string.Empty;

    /// <summary>风扇写入失败日志的节流时刻(按风扇)。失败时控制环会每拍重试, 不节流会每秒刷屏。</summary>
    private readonly Dictionary<FanType, long> _lastWriteFailLogMs = new();
    private const int WriteFailLogIntervalMs = 60_000;
    // static: DropCeilingForModeSwitch 是静态的(切档路径在 PerformanceModeController 里), 两者共用同一份 logger。
    private static readonly ILog Logger = LogManager.GetLogger(typeof(AutoFanControl));
    private CancellationTokenSource? _cts;
    private Task? _controlTask;
    private const int IntervalMs = 1000;
    
    private const int RPM_UNIT_DIVISOR = 100; // 1 unit = 100 RPM
    private const int MAX_FAN_BYTE = 58;      // 58 * 100 = 5800 RPM (官方 fastestMode 上限)
    // 下限不再是 0: 风扇停转会绕开 EC 自身温控, Blding64 护栏会硬性拒绝 0,
    // 曲线若算出 0 只会静默失败。统一以 1500 RPM 为全应用转速下限
    // (与默认曲线最低点、前端 FAN_MIN_RPM 一致)。
    private const int MIN_FAN_BYTE = 15;       // 15 * 100 = 1500 RPM

    // ── 噪音封顶 ─────────────────────────────────────────────────────
    // 用户在噪音封顶里选的是"绝对封顶": 转速宁可不涨, 温度交给降频去压。
    // 因此这一层的优先级高于安全下限表(ApplySafetyFloor)与升速分支 —— 那两个都只保证
    // "不少于/不少于曲线", 而这里保证"不多于"。顺序上是最后一道, 见 ProcessAndApplyFanSpeed。
    // 与 1500/5800 同一口径: 配置是 RPM, 硬件分辨率 100 RPM, 落盘值向下取整到格。
    // 必须 Floor 不能 Round: 3550 四舍五入成 36 格 = 3600 RPM, 就突破了用户设的 3550。
    // 界面滑块步长 100 摸不到这种值, 但 config.yaml 能手改 —— 而"绝不突破"是这条红线的全部内容。

    /// <summary>噪音封顶的转速上限(格, 向下取整)。null = 未启用。</summary>
    private static int? CeilingCapByte()
    {
        var fan = Bridge.Instance.Config?.Fan;
        if (fan is not { CeilingEnabled: true })
            return null;

        var bytes = (int)Math.Floor(fan.RpmCap / (double)RPM_UNIT_DIVISOR);
        return Math.Clamp(bytes, MIN_FAN_BYTE, MAX_FAN_BYTE);
    }

    /// <summary>
    /// 把转速压到上限以内。**所有写硬件的出口都必须过这里**, 包括安全下限表给出的地板值:
    /// 封顶生效期间 88℃→4500 那张表只能给出 4500, 写下去的是 3500。
    /// 看门狗自 2026-12-25 起只降功耗、不再写风扇, 因此已不存在绕过本函数的写入路径。
    /// </summary>
    private static int ApplyCeiling(int speedByte) =>
        CeilingCapByte() is int cap ? Math.Min(speedByte, cap) : speedByte;

    /// <summary>噪音封顶的硬件侧状态(仅本进程内有效, 供前端显示"是否真的下发了")。</summary>
    private static volatile bool _ceilingApplied;

    // ── 转速斜坡 ─────────────────────────────────────────────────────
    // 这不是调参旋钮, 而是"防单帧野值打满转速"的限幅器: 真机实测温度秒级变化
    // p99=5℃、最大 9℃, 而热质量决定真实水温不可能这样跳。限幅器与温控参数解耦,
    // 因为让用户去调"每秒最多变多少 RPM"只会把问题从温度域挪到转速域, 更难理解。
    //
    // 降温方向每秒最多退一格(100 RPM), 让高温状态多保持一会儿。升温方向**不设限**:
    // 真实的温度爬升必须能立刻追上, 安全优先于安静; 单帧野值由跟踪器和不灵敏带负责挡。
    private const int MaxRampDownBytePerSec = 1;

    // ── 噪音忍耐度三档 ────────────────────────────────────────────────
    // 一个旋钮同时驱动三件事: 曲线缩放、不灵敏带、安全下限阈值。
    // 只缩放曲线不够 —— 安全下限若不跟着动, 安静档会被下限顶回高转速, 档位形同虚设。
    // 数值来自 research/tools/fan_replay.py 离线重放(中等负载, 6 seed 平均):
    //   安静 32.1 dBA / 均衡 32.8 / 强冷 34.1; 90℃ 低档秒数 75 / 0 / 0。
    // 下限是"绕过不灵敏带的硬地板", 只在高温段生效, 与曲线缩放是叠加关系。
    private enum NoiseTier { Quiet, Balanced, Performance }

    /// <summary>曲线整体缩放。安静档压低全程转速, 强冷档抬高。</summary>
    private static float CurveScaleFor(NoiseTier t) => t switch
    {
        NoiseTier.Quiet => 0.85f,
        NoiseTier.Performance => 1.12f,
        _ => 1.0f,
    };

    /// <summary>不灵敏带宽度(℃)。安静档带更宽 → 写入次数从 14 降到 9, 转速更少变动。</summary>
    private static float HysteresisFor(NoiseTier t) => t switch
    {
        NoiseTier.Quiet => 8f,
        NoiseTier.Performance => 3f,
        _ => 5f,
    };

    /// <summary>安全下限表(温度℃, 转速格)。绕过不灵敏带, 温度到此转速必不低于此值。</summary>
    private static readonly (float TempC, int Byte)[] FloorTableQuiet =
        { (92f, 48), (95f, 56) };
    private static readonly (float TempC, int Byte)[] FloorTableBalanced =
        { (88f, 45), (91f, 50), (94f, 56) };
    private static readonly (float TempC, int Byte)[] FloorTablePerformance =
        { (86f, 45), (89f, 50), (92f, 56) };

    private static (float TempC, int Byte)[] FloorTableFor(NoiseTier t) => t switch
    {
        NoiseTier.Quiet => FloorTableQuiet,
        NoiseTier.Performance => FloorTablePerformance,
        _ => FloorTableBalanced,
    };

    // 退出滞回: 已生效的下限要解除, 需回落到「进入阈值 − 2℃」, 否则温度在阈值附近
    // 抖动会让下限反复进出, 那正是"转速一直在变"最难忍的形态。
    private const float FloorReleaseC = 2f;

    // ── 偏离存活期 ────────────────────────────────────────────────────
    // 转速持续高出当前曲线要求的幅度与时长上限 —— 超过就允许进入降速段, 不再干等
    // "比锚点低 FallGateC"。来历与口径见 InSustainedExcess 的注释:
    // 尖峰后温度平住时, 温度域的两个门槛都永远不满足, 高转速会永久停在那里。
    private const int ExcessReleaseBytes = 8;          // 8 格 = 800 RPM
    private const int ExcessReleaseSustainMs = 60_000; // 持续 60 秒

    private static NoiseTier CurrentTier()
    {
        var v = Bridge.Instance.Config.Fan.NoiseTolerance;
        return v switch { <= 0 => NoiseTier.Quiet, >= 2 => NoiseTier.Performance, _ => NoiseTier.Balanced };
    }

    // ═══════════════════════════════════════════════════════════════
    // ── 伺服巡航律 (2026-10-08 新增, FanSection.ServoMode 开启) ────
    // 与门槛步进律的关系: 同一曲线、同一安全件(下限表/看门狗/EcGuard),
    // 只是"从温度到转速命令"的那段换掉了。结构性区别(不是调参):
    //
    //   旧律: 温度越过门槛 → 一步跳到曲线值(陡段 ±1250 RPM) → 缓慢回退
    //         → 几十秒后再触发。环路增益 = 曲线斜率 × 散热增益(~0.7℃/100RPM)
    //         在用户曲线 82~85℃ 段 ≈ 4.4, 自激成 46 秒周期的锯齿。
    //   新律: 估计器连续出温 → 0.5℃ 滞回栅格 → 曲线查表得目标 → 与实际
    //         相差超过自适应死区才命令 → 斜坡滑行逼近(无阶跃)。
    //
    // 五个组成件(与 research/tools/fan_replay.py 的 ServoController 同构):
    //   1) 估计器: 5 帧中位窗去野值 + 双向 2.5℃/s 斜率限幅(真实 die 最快
    //      ~2.3℃/s, 80W/15J/K) + 斜率补偿中位窗滞后。稳态滞后 ~0.1℃,
    //      而旧律低通 τ=5s 对 1.5℃/s 斜坡滞后 5.95℃。
    //   2) 量化: 0.5℃ 栅格, 越过栅格中心 0.30℃ 才移格(滞回)。平台期
    //      ±0.4℃ 噪声不再改变目标转速 → 写入自然归零。
    //   3) 死区随局部曲线斜率自适应: 斜率 × 0.5℃ 折算成 RPM 格数, 下限 2 格。
    //      平缓段 ~200 RPM、陡坡段 ~500 RPM。这是唯一能压住高环路增益段
    //      自激的手段 —— 死区太小的任何控制器在增益 4+ 的环路里都振荡。
    //      升向死区只拦"目标略高于实际"的微动; 真实升温累积会持续越过死区,
    //      安全不受影响(下限表仍在, 且升向斜坡本身不限速的旧律特性保留)。
    //   4) 滑行: 升 ≤ 250 RPM/s、降 ≤ 100 RPM/s、真实降温(斜率 < -0.15℃/s)
    //      时降向 ≤ 200 RPM/s。命令与实际相差不足 1 格(100 RPM)不写。
    //   5) 保持: 目标低于实际时先保持 10 秒再降(升温永远优先); 检测到
    //      真实降温立即解除(游戏退出的温度塌落不被拖延)。
    // 设计取舍(离线仿真, 用户曲线, 游戏平台负载, 5 seed):
    //   峰值温度 88.4 → 87.8℃; 周期性大幅锯齿消失; 听感事件 46 → 118 次
    //   但振幅 ±2000 → ±300 RPM 且无周期。见 fan_replay.py 头部说明。
    // ═══════════════════════════════════════════════════════════════

    // ── 伺服律常量 ──
    private const int ServoWindow = 5;              // 中位窗帧数
    private const float ServoSlewCPerS = 2.5f;      // 估计器斜率限幅 (℃/s, 双向对称)
    private const float ServoSlopeEmaFast = 0.10f;  // 斜率 EMA 快系数
    private const float ServoBinC = 0.5f;           // 量化栅格 (℃)
    private const float ServoEnterC = 0.30f;        // 移格阈值(栅格中心±, 构成滞回)
    private const float ServoEcoFallCPerS = 0.15f;  // 判定真实降温的斜率阈值 (℃/s)
    private const float ServoHoldS = 10f;           // 降向保持 (s)
    private const float ServoRampUpUnitsPerS = 2.5f;   // 升速滑行 (格/s = 250 RPM/s)
    private const float ServoRampDnUnitsPerS = 1.0f;   // 降速滑行 (格/s = 100 RPM/s)
    private const float ServoEcoRampDnUnitsPerS = 2.0f; // 真实降温时降速滑行 (格/s)
    private const int ServoMinDeadUnits = 3;        // 自适应死区下限 (格; 3=300 RPM,
                                                     // 离线扫参 2/3/4 中 3 的听感事件数
                                                     // 与 4 接近而跟随更紧)

    private static bool ServoEnabled => Bridge.Instance.Config.Fan.ServoMode;

    /// <summary>伺服律的每风扇状态。与门槛律共用 FanState 结构(复用 LastAppliedByte 等)。</summary>
    private sealed class ServoState
    {
        public readonly float[] Window = new float[ServoWindow];
        public int WindowCount;
        public float Filtered = float.NaN;      // 斜率限幅后的跟踪值
        public float Slope;                     // 滤波斜率 (℃/s, EMA)
        public float SlopeEma;                  // |slope| 的慢 EMA, 死区自适应用
        public float Quantized = float.NaN;     // 量化后的决策温度 (0.5℃ 栅格)
        public float HoldLeftS;                 // 降向保持剩余秒数 (0 = 无保持)
        public int LastAppliedByte = -1;
    }

    private readonly Dictionary<FanType, ServoState> _servoStates = new()
    {
        { FanType.CPU, new ServoState() },
        { FanType.GPU, new ServoState() }
    };

    /// <summary>
    /// 伺服律: 输入原始温度与真实经过时间, 返回本拍应写入的转速格数(null = 不写)。
    /// 估算/量化/死区/保持/滑行五件全在这一个函数里, 与 fan_replay.py 的
    /// ServoController.step 一一对应 —— 改参数两处同步改。
    /// </summary>
    private int? ServoStep(FanType type, float rawTemp, double elapsedS, bool configChanged)
    {
        var st = _servoStates[type];

        // ① 估计器: 中位窗 → 斜率限幅 → 斜率补偿
        if (st.WindowCount < ServoWindow)
        {
            st.Window[st.WindowCount++] = rawTemp;
            if (st.WindowCount < ServoWindow)
                return st.LastAppliedByte < 0 ? null : st.LastAppliedByte; // 窗未满: 维持
        }
        else
        {
            Array.Copy(st.Window, 1, st.Window, 0, ServoWindow - 1);
            st.Window[ServoWindow - 1] = rawTemp;
        }
        var sorted = (float[])st.Window.Clone();
        Array.Sort(sorted);
        var median = sorted[ServoWindow / 2];

        var dt = Math.Clamp((float)elapsedS, 0.02f, 5.0f);
        if (float.IsNaN(st.Filtered))
        {
            st.Filtered = median;
            st.Slope = 0f;
        }
        else
        {
            var step = Math.Clamp(median - st.Filtered, -ServoSlewCPerS * dt, ServoSlewCPerS * dt);
            st.Filtered += step;
            st.Slope += ServoSlopeEmaFast * (step / dt - st.Slope);
        }
        st.SlopeEma += 0.05f * (Math.Abs(st.Slope) - st.SlopeEma);
        // 中位窗固有滞后 (k-1)/2 帧, 用滤波斜率补偿
        var est = st.Filtered + st.Slope * ((ServoWindow - 1) / 2f) * dt;

        // ② 量化: 0.5℃ 栅格带滞回
        if (float.IsNaN(st.Quantized))
            st.Quantized = MathF.Round(est / ServoBinC) * ServoBinC;
        while (est - st.Quantized > ServoEnterC) st.Quantized += ServoBinC;
        while (st.Quantized - est > ServoEnterC) st.Quantized -= ServoBinC;

        // ③ 曲线目标 + 自适应死区(升向)
        var tgt = Math.Clamp(CalculateFanSpeed(st.Quantized, type), MIN_FAN_BYTE, MAX_FAN_BYTE);
        var localSlopeRpmPerC = LocalCurveSlopeRpmPerC(st.Quantized, type);
        // 死区 = 曲线斜率×栅格 + 噪声项(|slope|EMA 的温度抖动折算), 下限 ServoMinDeadUnits
        var jitterUnits = st.SlopeEma * 3.0f * localSlopeRpmPerC / RPM_UNIT_DIVISOR;
        var dead = Math.Max(ServoMinDeadUnits,
            (int)Math.Ceiling(localSlopeRpmPerC * ServoBinC / RPM_UNIT_DIVISOR + jitterUnits));
        if (tgt > st.LastAppliedByte && st.LastAppliedByte >= 0 && tgt - st.LastAppliedByte < dead)
            tgt = st.LastAppliedByte;

        // ④ 保持与真实降温检测
        var eco = st.Slope < -ServoEcoFallCPerS;
        if (tgt < st.LastAppliedByte && st.LastAppliedByte >= 0)
        {
            if (eco) st.HoldLeftS = 0f;
            else if (st.HoldLeftS <= 0f) st.HoldLeftS = ServoHoldS;
        }
        else
        {
            st.HoldLeftS = 0f;
        }

        var effective = tgt;
        if (st.HoldLeftS > 0f)
        {
            st.HoldLeftS -= dt;
            effective = st.LastAppliedByte;
        }

        // ⑤ 冷启动 / 滑行
        if (st.LastAppliedByte < 0)
        {
            st.LastAppliedByte = tgt;
            return tgt;
        }

        // 配置热改: 当拍直接把目标按新曲线重算(同旧律 configChanged 语义)。
        // 死区/保持状态清零, 让用户拖动立即看到方向。
        if (configChanged)
        {
            st.HoldLeftS = 0f;
            var direct = Math.Clamp(CalculateFanSpeed(est, type), MIN_FAN_BYTE, MAX_FAN_BYTE);
            // 只在新目标更近时跳步; 避免编辑曲线时转速横向跳动
            if (Math.Abs(direct - st.LastAppliedByte) > Math.Abs(tgt - st.LastAppliedByte))
                tgt = direct;
        }

        var diff = effective - st.LastAppliedByte;
        int cmd;
        if (Math.Abs(diff) < 1)
        {
            cmd = st.LastAppliedByte; // 不足一格不写(隐式死区, 量级=硬件分辨率)
        }
        else
        {
            var rate = diff < 0
                ? (eco ? ServoEcoRampDnUnitsPerS : ServoRampDnUnitsPerS)
                : ServoRampUpUnitsPerS;
            cmd = st.LastAppliedByte + (int)MathF.Round(Math.Clamp(diff, -rate * dt, rate * dt));
        }

        // 安全下限: 与旧律同一张表(用估计值判定, 升温从不被死区/保持/滑行拖延)
        cmd = ApplySafetyFloor(type, est, cmd);
        cmd = ApplyCeiling(cmd);   // 两套律共用同一条绝对封顶, 不因切律而失效

        if (cmd == st.LastAppliedByte)
            return null;
        st.LastAppliedByte = cmd;
        return cmd;
    }

    /// <summary>
    /// 伺服律的写入包装: 把 ServoStep 的输出落到硬件并记日志。
    /// 日志格式与旧律完全一致(fan_replay.py 的 LOG_RE 同时可读), 只是附注里
    /// 带量化温度 —— 回放工具与"查表温度"口径核对用。
    /// </summary>
    private void ServoApply(FanType type, float rawTemp, double elapsedS, bool configChanged)
    {
        var st = _servoStates[type];
        var prevApplied = st.LastAppliedByte;
        var cmd = ServoStep(type, rawTemp, elapsedS, configChanged);
        if (cmd is not int speedByte)
            return;

        var curveNote = Math.Abs(st.Quantized - st.Filtered) >= 0.5f
            ? $" | 查表温度: {st.Quantized:F1}°C"
            : "";
        var rpm = speedByte * RPM_UNIT_DIVISOR;
        var ok = type == FanType.CPU
            ? Bridge.Instance.Fan.CpuFanSetSpeed((byte)speedByte)
            : Bridge.Instance.Fan.GpuFanSetSpeed((byte)speedByte);
        if (!ok)
        {
            // 写失败: 伺服状态字回退, 否则"保持/滑行"会以为硬件已经在这个转速上,
            // 下一拍既不会重试也不会降速。
            st.LastAppliedByte = prevApplied;
            LogWriteFailure(type, rpm);
            return;
        }

        if (type == FanType.CPU)
            Logger.Info($"CPU Temp: {st.Filtered:F1}°C | CPU Fan Applied: {rpm} RPM{curveNote}");
        else
            Logger.Info($"GPU Temp: {st.Filtered:F1}°C | GPU Fan Applied: {rpm} RPM{curveNote}");
        // 旧律的 FanState 锚点/请求值在伺服律下没有意义, 但 LastAppliedByte 保持同步,
        // 让两套律在用户切换时无缝衔接(切换后的第一拍从当前实际转速出发)。
        lock (_states)
        {
            var state = _states[type];
            state.LastAppliedByte = speedByte;
            state.ReleaseRequestByte = speedByte;
            state.LastDecisionTemp = st.Filtered;
        }
    }

    /// <summary>GPU 读不到温度时伺服律的回退值: 估计值(非冻结)。</summary>
    private float GetServoTemp(FanType type)
    {
        var st = _servoStates[type];
        return float.IsNaN(st.Filtered) ? 0f : st.Filtered;
    }

    /// <summary>
    /// FanCurveMerge 共同决策温度用的量化值探针: 只推进中位窗与量化, 不产生命令。
    /// 与 ServoStep 的前半段共享状态 —— ServoStep 随后推进时会用同一个窗。
    /// </summary>
    private float ServoQuantizedOf(FanType type, float rawTemp)
    {
        var st = _servoStates[type];
        return float.IsNaN(st.Quantized) ? rawTemp : st.Quantized;
    }

    /// <summary>曲线在 temp 处的局部斜率 (RPM/℃)。端点取相邻段; 退化段返回 0。</summary>
    private static float LocalCurveSlopeRpmPerC(float temp, FanType type)
    {
        var config = Bridge.Instance.Config.Fan;
        var points = (type == FanType.CPU ? config.CpuFanCurve : config.GpuFanCurve)?
            .OrderBy(p => p.temp).ToList();
        if (points == null || points.Count < 2)
            return 0f;

        int i;
        for (i = 0; i < points.Count - 1; i++)
            if (temp <= points[i + 1].temp) break;
        var p1 = points[i];
        var p2 = points[Math.Min(i + 1, points.Count - 1)];
        if (p2.temp <= p1.temp) return 0f;
        return Math.Abs(p2.speed - p1.speed) / (float)(p2.temp - p1.temp);
    }


    // ── 温度跟踪参数 ─────────────────────────────────────────────────
    // 一次控制循环里同时维护两个跟踪器(见 UpdateTrackers), 都是双向一阶低通, 区别只在时间常数:
    //   Attack  —— 时间常数小(默认 5 秒), 用于**升速判定并直接给出升速目标**;
    //   Release —— 时间常数大(默认 60 秒), 用于**降速目标**, 也是"保持高转速"的时间来源。
    // 两者都取自同一个 1 秒温度读数。单帧野值(实测最大 +9℃/秒)由时间常数挡,
    // 持续漂移由下面两个门槛挡。
    private int AttackTimeConstantS => Math.Clamp(Bridge.Instance.Config.Fan.TempAttackS, 2, 60);
    private int ReleaseTimeConstantS => Math.Clamp(Bridge.Instance.Config.Fan.TempReleaseS, 10, 300);

    // 不灵敏带是**不对称**的, 且两个方向都从同一个用户旋钮换算:
    // 升速门槛 ≈ 0.6×, 降速门槛 ≈ 1.6×(至少比升速门槛多 1℃)。
    // 方向不对称正是"进入高转速后即使温度下降也保持更久"的直接实现 —— 升速只需
    // 确认 3℃ 的真实升温, 降速却要等温度从上次决策点回落 8℃。一个旋钮仍然只讲一件事
    // ("多大变化才算变化"), 用户不必理解两个数。
    // 门槛按当前档位取值: 档位表里的 HysteresisFor 覆盖配置里的 TempHysteresisC,
    // 因为噪音档位必须同时移动"带宽度"和"下限阈值"才能真的改变噪音, 单独挪一个无效。
    // 用户若在设置页手动改过 TempHysteresisC, 仍以档位为准 —— 档位是更上层的意图表达。
    private float RiseGateC => Math.Max(2f, MathF.Round(HysteresisFor(CurrentTier()) * 0.6f, MidpointRounding.AwayFromZero));
    private float FallGateC => Math.Max(RiseGateC + 1f, MathF.Round(HysteresisFor(CurrentTier()) * 1.6f, MidpointRounding.AwayFromZero));

    private class FanState
    {
        /// <summary>慢速降温跟踪值 —— 查曲线用的就是它, 日志里的温度也是它。</summary>
        public float ReleaseTemp { get; set; } = -1f;

        /// <summary>快速升温跟踪值 —— 只参与"是否允许升速"的判定。</summary>
        public float AttackTemp { get; set; } = -1f;

        /// <summary>上一次真正写入硬件后所锚定的温度(决策温度), 用于温度域不灵敏带。</summary>
        public float LastDecisionTemp { get; set; } = float.NaN;

        /// <summary>实际写入硬件的转速格数(-1 = 本进程尚未写过)。</summary>
        public int LastAppliedByte { get; set; } = -1;

        /// <summary>
        /// 降温方向的目标缓存。每次写出后与硬件实际值对齐, 因此在"不灵敏带挂起"期间
        /// 它不会累积出一个与硬件相反的请求。
        /// </summary>
        public int ReleaseRequestByte { get; set; } = -1;

        /// <summary>
        /// 是否已进入"降速段"。降速门槛(FallGateC)只负责判定"可以开始降了",
        /// 一旦进入, 就每秒退一格直到追上曲线 —— 见 ProcessAndApplyFanSpeed。
        /// 没有这个标志时, 每一格都要重新等一次门槛(锚点随每次写出刷新),
        /// 实际退化成"每 FallGateC 度才降 100 RPM"。
        /// </summary>
        public bool Descending { get; set; }

        /// <summary>
        /// "转速持续高出曲线"的起算时刻(TickCount64; 0 = 当前没有超限)。见 InSustainedExcess。
        /// </summary>
        public long ExcessSinceMs { get; set; }
    }
    
    private readonly Dictionary<FanType, FanState> _states = new()
    {
        { FanType.CPU, new FanState() },
        { FanType.GPU, new FanState() }
    };

    /// <summary>
    /// 曲线服务是否在运行。**这是查询: 恒 Success = true, 运行态在 Data。**
    /// 契约: `CommandResult.Success` 只表达"这次查询/命令本身成不成功", 业务取值一律进 Data;
    /// **不要**把运行态塞进 Success —— 2026-10-06 修过一次。前端 `useAppliedFeatures.readOne`
    /// 把 `Success !== true` 当"读取失败", `judgeRemoval` 又要求 state === 'ok', 于是旧写法
    /// (`Success = _isRunning`) 让看板 fan.curve 行在曲线没跑(正常态)时显示"读取失败",
    /// 点「移除」时三步真下发却判"未确认移除成功" —— 两个方向都是假红。
    /// 同族第二处(FanController.GetMaxFanSpeedSwitch)一并修; 见 docs/UI重构_最终方案_v4.md §14.11。
    /// </summary>
    public CommandResult IsRunning()
    {
        return new CommandResult(true, _isRunning ? "自动风扇控制正在运行" : "自动风扇控制没有在运行中", _isRunning);
    }

    public CommandResult Start()
    {
        if (_isRunning)
            return new CommandResult(true, "自动风扇控制已经运行中");
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _controlTask = Task.Factory.StartNew(
            () => ControlLoop(token),
            token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default
        );
        Thread.Sleep(50);
        return new CommandResult(true, "自动风扇控制启动");
    }

    /// <summary>
    /// 停止自动风扇控制。三态语义, 三态都要保住(2026-10-06 修, 别再写反):
    ///   1. 本来就没在跑              → Success = true (幂等, 调用方可以无脑调用)
    ///   2. 真停成功(循环已在 2s 内退出) → Success = true
    ///   3. 2s 内没退出来(循环卡在硬件读取, 或异常分支的 2s 退避里) → Success = false, Message 如实说明
    /// 旧实现把 finally 之后的 _isRunning 当返回值, 于是「真停成功」报 false、「本来没跑」报 true,
    /// 语义正好反了: 前端按 Success 判步骤成败, 于是停止这一步判 failed、后续撤 0xB20 掩码
    /// 与落盘 Fan.Enabled=false 永不执行 —— EC 温控接不回来, 风扇停在最后一次写入的转速上。
    /// 返回值只是命令侧证据: 调用方仍须独立回读 IsRunning() 才敢动掩码(useFanCurveEditor/useAppliedFeatures)。
    /// </summary>
    public CommandResult Stop()
    {
        if (!_isRunning)
            return new CommandResult(true, "自动风扇控制没有在运行中");
        Logger.Info("Auto Fan Control stopping...");
        _cts?.Cancel();

        var task = _controlTask;
        var exited = task == null;
        if (task != null)
        {
            try
            {
                // Wait(timeout) 返回 true = 任务在超时内结束; false = 控制循环还活着
                exited = task.Wait(2000);
            }
            catch (AggregateException ex)
            {
                // 循环以异常结束: 任务确实已退出(服务停了), 但原因要记下来
                exited = true;
                Logger.Error($"Auto Fan Control loop faulted: {ex.InnerException?.Message ?? ex.Message}");
            }
            catch (Exception ex)
            {
                Logger.Error(ex.Message);
            }
        }

        if (!exited)
        {
            // 循环没退出来 = 它随时可能再写硬件。这里**绝不能**清 _isRunning 装成已停:
            // 调用方一旦误以为停成功就会去撤手动掩码, 而曲线下一拍又把掩码写回来。
            Logger.Warn("Auto Fan Control stop timed out: control loop still running.");
            return new CommandResult(false, "自动风扇控制停止超时：控制循环仍在运行，请重试", _isRunning);
        }

        _isRunning = false;
        return new CommandResult(true, "自动风扇控制已停止");
    }

    /// <summary>
    /// EC 写入重试。令牌桶(单命令突发 5 次、每秒补 3 个)是按命令码算的: 用户在 CPU 页
    /// 点完「应用」(4 次 CPUPower 写入)立刻点封顶开关时, 桶里可能只剩 1 个 token ——
    /// 那不是硬件拒绝, 是限流。等一个补充周期再试一次, 比把"限流"报成"写不进去"更接近真相。
    /// 只用于封顶这一条短事务; 不要推广到常规写入路径, 那会把闸门限流的意义抹掉。
    /// 最坏情况: 四个写入点各重试一次 = 约 1.6s 阻塞, 期间前端开关一直转圈 —— 接受。
    /// </summary>
    private static CommandResult CpuPowerWriteWithRetry(Func<CommandResult> write)
    {
        var first = write();
        if (first.Success)
            return first;

        System.Threading.Thread.Sleep(400);   // 3 token/s ⇒ 400ms 补回 1.2 个, 够一次写入
        return write();
    }

    /// <summary>
    /// 噪音封顶的唯一入口。前端不自己拼下发顺序 —— 温度墙属于 EC 的自定义功耗子状态,
    /// "先开 23 再写墙"的顺序写错一次 EC 就静默拒绝, 而风扇那边看起来一切正常。
    ///
    /// 顺序即安全语义: **先让降频落地, 成功了才允许转速上限生效**。
    /// 反过来(先封顶再降频)会留下一个"风扇被压住、降频还没生效"的窗口 ——
    /// 那正是这个功能最危险的形态, 不允许出现。
    ///
    /// 温度墙一旦下发失败就整体放弃并关掉 23: 只有转速上限没有温度墙, 等于把
    /// 98℃ 看门狗与 88~95℃ 安全下限表一起作废, 却什么都没换来。
    /// </summary>
    public CommandResult SetNoiseCeiling(bool enabled, int rpmCap, int tempWallC)
    {
        if (!enabled)
            return DisableNoiseCeiling();

        // 与前端 FAN_MIN_RPM / FAN_MAX_RPM 同口径; 温度墙上下限与 HwWriteGate 里
        // CpuTempWall 的值域(60~100)一致, 免得这里放过一个闸门稍后会拒绝的值。
        var cap = Math.Clamp(rpmCap, 1500, 5800);
        var wall = Math.Clamp(tempWallC, 60, 100);

        // ── 已经生效时的两条快路 ────────────────────────────────────────────
        // 这条事务要在宿主 UI 线程上写 4 次 EC(撞上闸门限流时每次还要睡 400ms 等令牌),
        // 实测整条 1.2~1.6 秒。前端滑块一次拖动就会连发几十次, 后面的调用等满 8 秒超时,
        // 界面只剩一摞"桥接调用超时"(2026-11-02 现场: 70 分钟 101 次启用、231 次限流拦截)。
        // 因此: 参数没变 → 什么都不做; 只改了值 → 只补写温度墙。功耗子状态 / SPL / SPPT /
        // 频率都是**首次**启用时写好的, 重来一遍只是多占一次 UI 线程。
        //
        // 判据必须读一次硬件: 自定义功耗子状态除了本类, 前端 stores/mode.ts 的 followFirmware
        // 也会关掉它, 那条路不经过撤销封顶 —— 只看 _ceilingApplied 会得出"墙还在"的假绿。
        // 读一次 WMI 比盲写四次便宜得多。读失败/读不到一律当"没开", 落到完整事务去重建。
        try
        {
            var customProbe = Bridge.Instance.CPU.GetCustomMode();
            var customOpen = customProbe.Success && customProbe.Data is true;
            if (_ceilingApplied && Bridge.Instance.Config.Fan.CeilingEnabled && customOpen)
            {
                // 上限要有执行者。Start() 自己幂等, 服务被停掉时这里补起来。
                Start();

                if (Bridge.Instance.Config.Fan.RpmCap == cap &&
                    Bridge.Instance.Config.Fan.CeilingTempWallC == wall)
                    return new CommandResult(true, $"噪音封顶已在生效: 转速 ≤ {cap} RPM, EC 温度墙 {wall}℃");

                var retuned = CpuPowerWriteWithRetry(() => Bridge.Instance.CPU.SetCPUTempWall((byte)wall));
                if (!retuned.Success)
                {
                    // 不放弃封顶: 旧墙还在生效, 这时候把降频通道一起关掉才是更坏的形态。
                    Logger.Error($"噪音封顶参数未更新: 温度墙 {wall}℃ 写入失败({retuned.Message}), 仍按原值生效");
                    return new CommandResult(false, $"温度墙 {wall}℃ 未写入, 仍按原值生效: {retuned.Message}");
                }

                Bridge.Instance.UpdateFanCeiling(true, cap, wall);
                Logger.Warn($"噪音封顶参数已更新: 转速 ≤ {cap} RPM, EC 温度墙 {wall}℃ " +
                            "(仅补写温度墙; SPL/SPPT/频率沿用首次启用时的值)");
                return new CommandResult(true, $"封顶参数已更新: 转速 ≤ {cap} RPM, CPU 到 {wall}℃ 自动降频");
            }
        }
        catch (Exception ex)
        {
            // 快路自身出错就照旧走完整事务 —— 它会把该写的都写一遍, 这里不必单独收尾。
            Logger.Warn("噪音封顶快路探测失败, 改走完整事务: " + ex.Message);
        }

        try
        {
            var cpu = Bridge.Instance.Config.Cpu.Custom;

            var open = CpuPowerWriteWithRetry(() => Bridge.Instance.CPU.SetCustomMode(true));
            if (!open.Success)
                return new CommandResult(false, $"打开自定义功耗子状态失败: {open.Message}");

            var wallRes = CpuPowerWriteWithRetry(() => Bridge.Instance.CPU.SetCPUTempWall((byte)wall));
            if (!wallRes.Success)
            {
                AbortCeiling();
                Logger.Error($"噪音封顶已放弃: 温度墙 {wall}℃ 写入失败({wallRes.Message}), 不启用转速上限");
                return new CommandResult(false,
                    $"写温度墙 {wall}℃ 失败, 已放弃噪音封顶: {wallRes.Message}");
            }

            // 自定义功耗子状态会接管 SPL/SPPT: 不补写就沿用上一次残留的自定义值,
            // 用户看到的是 CPU 页那套参数、实际跑着别的功耗。与 SelfStart.CPU() 同口径。
            // 这两项失败不放弃封顶 —— 核心是温度墙(降频)与转速上限, 但不许静默吞掉。
            var lp = CpuPowerWriteWithRetry(
                () => Bridge.Instance.CPU.SetCpuLongPower(cpu.CpuLongPower));
            var sp = CpuPowerWriteWithRetry(
                () => Bridge.Instance.CPU.SetCpuShortPower(cpu.CpuShortPower));
            if (!lp.Success || !sp.Success)
            {
                Logger.Warn($"噪音封顶已生效, 但功耗参数补写失败(SPL={lp.Success}/SPPT={sp.Success}): " +
                            $"{lp.Message} / {sp.Message}; 自定义功耗态可能沿用上一次的值");
            }
            Bridge.Instance.Power.SetCPUMaxFrequency(cpu.CpuMaxFrequency);
            if (cpu.CpuTurbo) Bridge.Instance.Power.EnableTurbo();
            else Bridge.Instance.Power.DisableTurbo();

            // 转速上限必须有人执行: 曲线服务不在跑时没有任何人写转速, 上限也就无从谈起。
            Start();
            Bridge.Instance.UpdateFanCeiling(true, cap, wall);
            _ceilingApplied = true;
            // 启动时自动应用在后台线程里完成；若界面已经先读到旧的 Enabled=false，这条通知
            // 会让它重新拉配置与硬件侧 Applied，避免界面一直停在「未启用」的假状态。
            Bridge.Instance.NotifyWeb("{\"type\":\"noise-ceiling\",\"enabled\":true}");

            Logger.Warn($"噪音封顶已启用: 转速 ≤ {cap} RPM, EC 温度墙 {wall}℃ " +
                        "(封顶期间过热兜底仅剩温度墙与 CPU 自带 PROCHOT)");
            return new CommandResult(true,
                $"噪音封顶已启用: 转速 ≤ {cap} RPM, CPU 到 {wall}℃ 自动降频");
        }
        catch (Exception ex)
        {
            Logger.Error("噪音封顶启用异常: " + ex.Message, ex);
            AbortCeiling();
            return new CommandResult(false, "噪音封顶启用异常: " + ex.Message);
        }
    }

    /// <summary>
    /// 封顶未生效时记住一组参数，供下次在界面上开启或启动时自动应用。只写配置，
    /// 不打开命令 23、不写 EC —— 不能借“保存”之名绕过 SetNoiseCeiling 的安全顺序。
    /// </summary>
    public CommandResult SaveNoiseCeilingProfile(int rpmCap, int tempWallC)
    {
        if (Bridge.Instance.Config.Fan.CeilingEnabled)
            return new CommandResult(false, "噪音封顶正在生效，请直接调整参数或先关闭它");

        var cap = Math.Clamp(rpmCap, 1500, 5800);
        var wall = Math.Clamp(tempWallC, 60, 100);
        Bridge.Instance.UpdateFanCeilingProfile(
            cap, wall, Bridge.Instance.Config.Fan.CeilingAutoApplyOnBoot);
        Logger.Warn($"噪音封顶参数已记录: 转速 ≤ {cap} RPM, EC 温度墙 {wall}℃");
        return new CommandResult(true, $"已记住噪音封顶参数: 转速 ≤ {cap} RPM, 温度上限 {wall}℃");
    }

    /// <summary>
    /// 只改“启动时自动应用”的意愿。方向不论开或关都不当场启用/关闭封顶，当前是否生效
    /// 仍由 SetNoiseCeiling 管；下次进程启动时 SelfStart 才会按这份记录重新启用。
    /// </summary>
    public CommandResult SetCeilingAutoApplyOnBoot(bool enabled)
    {
        var fan = Bridge.Instance.Config.Fan;
        Bridge.Instance.UpdateFanCeilingProfile(fan.RpmCap, fan.CeilingTempWallC, enabled);
        Logger.Warn(enabled
            ? $"已记住噪音封顶参数: 转速 ≤ {fan.RpmCap} RPM, EC 温度墙 {fan.CeilingTempWallC}℃；下次启动自动应用"
            : "已关闭噪音封顶的启动时自动应用");
        return new CommandResult(true, enabled ? "启动时将自动应用噪音封顶" : "已关闭启动时自动应用");
    }

    /// <summary>
    /// 放弃封顶时的统一收尾。温度墙拿不到(或整条事务中途炸了), 转速上限就一寸也不能留 ——
    /// 「只封顶不降频」正是本功能最危险的形态: 风扇被压住、温度没人管, 而 88~95℃ 下限表
    /// 和 98℃ 看门狗又都被封顶作废了。配置侧与工作侧一起收回, 再把命令 23 关掉。
    ///
    /// 典型触发: 用户开着封顶去拖转速滑块, 重走 SetNoiseCeiling 时温度墙被令牌桶拒掉。
    /// 那时如果不收回配置, CeilingCapByte 照旧生效 —— 界面上还写着「生效中」。
    /// </summary>
    private static void AbortCeiling()
    {
        if (Bridge.Instance.Config.Fan.CeilingEnabled || _ceilingApplied)
        {
            Bridge.Instance.UpdateFanCeiling(false);
            _ceilingApplied = false;
        }

        try { Bridge.Instance.CPU.SetCustomMode(false); }
        catch { /* 收敛失败不得掩盖真正的原因 */ }
    }

    /// <summary>
    /// 关闭噪音封顶: 先把转速上限从配置里收回, 再关命令 23 把功耗交还固件档位。
    /// 顺序与启用相反、同样重要 —— 温度墙随命令 23 一起失效, 转速上限必须先撤,
    /// 否则会出现一瞬间的"只封顶不降频"。配置落盘先于关 23, 保证下次开机不会
    /// 在没有温度墙的情况下重新封顶。
    /// </summary>
    private CommandResult DisableNoiseCeiling()
    {
        try
        {
            Bridge.Instance.UpdateFanCeiling(false);
            _ceilingApplied = false;
            // 状态已经变了就要让界面知道。关封顶不只有开关这一个入口(还有 mode.ts 的
            // 「跟随固件」), 卡片靠这条消息刷新; 少了它, 配置里已经关掉、界面还写生效中。
            Bridge.Instance.NotifyWeb("{\"type\":\"noise-ceiling\",\"enabled\":false}");

            var closed = Bridge.Instance.CPU.SetCustomMode(false);
            if (!closed.Success)
            {
                // 转速上限已经撤了, 用户要的"别吵"已经做到; 但温度墙可能还停在封顶值,
                // 这件事必须让前端走到「未确认」分支, 不能报成功 —— 否则界面说"已关闭",
                // 而机器还在按 88℃ 降频, 用户只会觉得性能莫名其妙掉了。
                Logger.Warn($"关闭自定义功耗子状态未被接受: {closed.Message}。EC 温度墙可能仍停在封顶值");
                return new CommandResult(false,
                    "转速上限已解除，但功耗子状态关闭未被接受（温度墙可能仍生效）");
            }

            Logger.Warn("噪音封顶已关闭: 转速上限解除, 功耗与温度墙交还固件档位");
            return new CommandResult(true, "噪音封顶已关闭");
        }
        catch (Exception ex)
        {
            Logger.Error("关闭噪音封顶异常: " + ex.Message, ex);
            return new CommandResult(false, "关闭噪音封顶异常: " + ex.Message);
        }
    }

    /// <summary>
    /// 噪音封顶当前状态。**这是查询: 恒 Success = true, 取值在 Data**(同 IsRunning 的契约)。
    /// Applied 与 Enabled 是两件事: 前者是"本进程确实把温度墙下发 successfully 了",
    /// 后者只是配置意图 —— 配置说开着但 Applied=false, 说明硬件侧没落地, 前端要提示。
    /// </summary>
    public CommandResult GetNoiseCeiling()
    {
        var fan = Bridge.Instance.Config.Fan;
        var info = new NoiseCeilingInfo
        {
            Enabled = fan.CeilingEnabled,
            Applied = _ceilingApplied,
            RpmCap = fan.RpmCap,
            TempWallC = fan.CeilingTempWallC,
        };
        return new CommandResult(true, "获取成功", info);
    }

    /// <summary>启动时按配置恢复封顶(SelfStart 调用): 配置说开着, 就记成已下发。</summary>
    internal static void MarkCeilingApplied(bool applied) => _ceilingApplied = applied;

    /// <summary>
    /// 开机恢复封顶但温度墙没确认写进去。转速上限照样会生效(配置在, 控制循环就在压),
    /// 而降频不知道有没有 —— 这种"只封顶不降频"必须留痕, 前端也会显示「未确认」。
    /// </summary>
    internal static void WarnCeilingNotAppliedOnBoot(int tempWallC, bool opened)
    {
        Logger.Error($"启动恢复噪音封顶失败: 温度墙 {tempWallC}℃ 未确认下发" +
                     (opened ? "（命令 23 已打开）" : "（命令 23 都没打开）") +
                     " —— 转速上限仍在生效, 但降频可能没生效");
    }

    /// <summary>
    /// 撤掉 0xB20 手动掩码(交还 EC 风扇控制)时同步收回封顶。由 FanController.RemoveFanSpeed
    /// 统一调用 —— 曲线页三步与看板「移除」都要经过它, 在那里收口才没有漏网的入口。
    /// 不收回的后果是「只封顶不降频」的镜像版: 温度墙还在限性能, 转速却已交给 EC,
    /// 用户看到的是"移除之后反而更卡"。
    /// </summary>
    /// <param name="preserveAutoApplyOnBoot">
    /// 正常退出、崩溃恢复与过温看门狗释放只是在收尾当前接管，保留用户勾选的启动时
    /// 自动应用；用户主动点「交还 EC」或看板移除则传 false，把这份意愿一并取消，
    /// 否则下次启动会自动重新接管，推翻用户明确做出的交还。
    /// </param>
    internal static void RevokeCeilingOnHandoff(bool preserveAutoApplyOnBoot = false)
    {
        var fan = Bridge.Instance.Config.Fan;
        if (fan.CeilingEnabled)
        {
            Bridge.Instance.UpdateFanCeiling(false);
            _ceilingApplied = false;
            Logger.Warn("已交还 EC 风扇控制, 同步撤销噪音封顶: 转速上限与温度墙一起收回");
            try { Bridge.Instance.CPU.SetCustomMode(false); }
            catch { /* 收敛失败不得阻塞交还流程 */ }
        }

        if (!preserveAutoApplyOnBoot && Bridge.Instance.Config.Fan.CeilingAutoApplyOnBoot)
        {
            Bridge.Instance.UpdateFanCeilingProfile(
                Bridge.Instance.Config.Fan.RpmCap, Bridge.Instance.Config.Fan.CeilingTempWallC, false);
            Logger.Warn("用户交还 EC 风扇控制: 已关闭噪音封顶的启动时自动应用");
        }
    }

    /// <summary>
    /// 启动时的一致性修正: 配置里「已交还 EC」(Fan.Enabled=false) 却还留着噪音封顶,
    /// 说明有一条移除路径漏关了封顶 —— 例如看板「移除」与曲线页「交还 EC」并不是同一份实现。
    /// 以"用户交还了风扇"为准把封顶清掉: 否则 SelfStart 的 ceiling 分支会把曲线服务
    /// 重新拉起来, 用户看到的是"交了又自己回来"。
    /// </summary>
    internal static void ClearStaleCeilingOnBoot()
    {
        var fan = Bridge.Instance.Config?.Fan;
        if (fan is not { CeilingEnabled: true })
            return;

        Bridge.Instance.UpdateFanCeiling(false);
        _ceilingApplied = false;
        Logger.Warn("启动一致性修正: 风扇已交还 EC, 但噪音封顶仍开着 —— 已清除封顶并关掉自定义功耗子状态");
        try { Bridge.Instance.CPU.SetCustomMode(false); }
        catch { /* 收敛失败不得阻塞启动 */ }

        // Fan.Enabled=false 是用户明确交还的证据；残留的自动应用意愿不能再在下次
        // 启动反悔。这里顺手清掉，避免本次忽略、下次没有残留封顶时又把它复活。
        if (fan.CeilingAutoApplyOnBoot)
        {
            Bridge.Instance.UpdateFanCeilingProfile(fan.RpmCap, fan.CeilingTempWallC, false);
            Logger.Warn("启动一致性修正: 已关闭噪音封顶的启动时自动应用");
        }
    }

    /// <summary>
    /// 切档会关掉命令 23, EC 温度墙随之失效 —— 此时若还留着转速上限, 就成了
    /// "只封顶不降频": 风扇被压住、降频通道已经没了, 那正是本功能最危险的形态。
    /// 所以切档必须把封顶整体作废, 让安全下限表与 98℃ 看门狗重新拿回控制权。
    ///
    /// 这里只作废配置与状态, 不碰风扇硬件: 调用方正在切档, 控制循环下一拍会按
    /// 新曲线收敛, 在这里再写一次转速只会和档位写入抢时序。
    /// </summary>
    internal static void DropCeilingForModeSwitch()
    {
        var fan = Bridge.Instance.Config?.Fan;
        if (fan is not { CeilingEnabled: true })
            return;

        Bridge.Instance.UpdateFanCeiling(false);
        _ceilingApplied = false;
        Logger.Warn("切档会关闭命令 23, 噪音封顶已随之撤销: 转速上限收回, 风扇交还 EC 固件温控");
        Bridge.Instance.NotifyWeb("{\"type\":\"noise-ceiling\",\"enabled\":false}");
    }

    private void ControlLoop(CancellationToken token)
    {
        _isRunning = true;
        Logger.Info("Auto Fan Control started with Cross-Cooling Algorithm.");
        
        lock (_states)
        {
            _states[FanType.CPU] = new FanState();
            _states[FanType.GPU] = new FanState();
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // 采样周期用真实经过时间: 循环里还有两次 WMI 读取, 标称 1000ms 会漂,
                    // 而时间常数按秒定义, 用标称值会让滤波强度随负载变化。
                    var nowMs = Environment.TickCount64;
                    if (nowMs < _lastLoopTickMs) _lastLoopTickMs = nowMs;
                    var elapsedS = _lastLoopTickMs == 0 ? 1.0 : (nowMs - _lastLoopTickMs) / 1000.0;
                    _lastLoopTickMs = nowMs;

                    var fanCfg = Bridge.Instance.Config.Fan;

                    var cpuTempResult = Bridge.Instance.CPU.GetCPUThermometer();
                    if (!cpuTempResult.Success || cpuTempResult.Data is null)
                    {
                        Task.Delay(IntervalMs, token).Wait(token);
                        continue;
                    }

                    float rawCpuTemp = Convert.ToSingle(cpuTempResult.Data);
                    // 读取失败时底层返回 byte.MaxValue(255)。若把它当真实高温送进曲线，会被夹到
                    // 上限，出现「没有温度数据却把风扇拉满」。0 与 ≥150℃ 同样不可信，本轮不写硬件。
                    if (!float.IsFinite(rawCpuTemp) || rawCpuTemp <= 0 || rawCpuTemp >= 150)
                    {
                        Task.Delay(IntervalMs, token).Wait(token);
                        continue;
                    }

                    var gpuTempResult = Bridge.Instance.NvidiaGpu.GetGpuTemperature();
                    // 读不到独显温度时沿用 GPU 自己的上一次跟踪值, 不要回退成 CPU 温度:
                    // 本机 CPU 单调 80~86℃, 一旦回退, 只接一路 GPU 风扇也会被 CPU 拽到高转速,
                    // 与"各自跟随自己温度"的设计相互抵消。(实测日志中该分支从未触发。)
                    float rawGpuTemp = ServoEnabled
                        ? GetServoTemp(FanType.GPU)
                        : GetReleaseTemp(FanType.GPU);
                    if (gpuTempResult.Success && gpuTempResult.Data is not null)
                    {
                        var gpuReading = Convert.ToSingle(gpuTempResult.Data);
                        if (float.IsFinite(gpuReading) && gpuReading > 0 && gpuReading < 150)
                            rawGpuTemp = gpuReading;
                    }

                    // 放到温度校验之后：本轮因无效读数跳过时，不能先把新配置指纹记成已消费；
                    // 否则下一个有效读数那拍收不到 configChanged，用户的曲线修改要等下一次温度变化才生效。
                    // 配置热改(曲线页拖动即存盘)必须当拍生效 —— 见 ProcessAndApplyFanSpeed 的
                    // configChanged 分支。指纹只覆盖控制律真正用到的项, 改日志级别之类不会触发。
                    var fingerprint = FanConfigFingerprint();
                    var configChanged = !string.Equals(
                        fingerprint, _lastFanConfigFingerprint, StringComparison.Ordinal);
                    _lastFanConfigFingerprint = fingerprint;

                    if (ServoEnabled)
                    {
                        // 伺服巡航律: 无门槛、无锚点, 估计→量化→死区→保持→滑行一拍出令。
                        // FanCurveMerge 语义保留: 取两路估计温度中更热的一路喂给两台风扇,
                        // 转速相同 → 拍频消失; 共同决策对象从"慢跟踪值"换成"估计值"。
                        if (fanCfg.FanCurveMerge)
                        {
                            var cpuQ = ServoQuantizedOf(FanType.CPU, rawCpuTemp);
                            var gpuQ = ServoQuantizedOf(FanType.GPU, rawGpuTemp);
                            var shared = cpuQ >= gpuQ ? rawCpuTemp : rawGpuTemp;
                            ServoApply(FanType.CPU, shared, elapsedS, configChanged);
                            ServoApply(FanType.GPU, shared, elapsedS, configChanged);
                        }
                        else
                        {
                            ServoApply(FanType.CPU, rawCpuTemp, elapsedS, configChanged);
                            ServoApply(FanType.GPU, rawGpuTemp, elapsedS, configChanged);
                        }
                    }
                    else
                    {
                        var (cpuRelease, cpuAttack) = UpdateTrackers(FanType.CPU, rawCpuTemp, elapsedS);
                        var (gpuRelease, gpuAttack) = UpdateTrackers(FanType.GPU, rawGpuTemp, elapsedS);

                        if (fanCfg.FanCurveMerge)
                        {
                            // 两风扇取同一目标: 转速相同 → 音高相同 → 拍频(beating)消失。
                            // 取两路各自"降温跟踪值"中更热的一路作为共同决策温度, 于是两个
                            // 风扇在同一温度锚点上做同一次判断, 不灵敏带不会各走各的。
                            if (cpuRelease >= gpuRelease)
                            {
                                ProcessAndApplyFanSpeed(FanType.CPU, cpuRelease, cpuAttack, configChanged);
                                ProcessAndApplyFanSpeed(FanType.GPU, cpuRelease, cpuAttack, configChanged);
                            }
                            else
                            {
                                ProcessAndApplyFanSpeed(FanType.CPU, gpuRelease, gpuAttack, configChanged);
                                ProcessAndApplyFanSpeed(FanType.GPU, gpuRelease, gpuAttack, configChanged);
                            }
                        }
                        else
                        {
                            // 各自跟随自己的温度。原先这里有一条 0.85 的"共享热管交叉同步":
                            // 冷的一侧会被热的一侧拖上去 —— 实测 GPU 56℃ 时 GPU 风扇被顶到
                            // 3400 RPM, 而它按自己的曲线只需 1500~1800 RPM。那是纯软件引入、
                            // 零散热收益的噪音源, 两个不同转速叠加出的拍频也正是
                            // "噪音一直在变"里最难忍的那部分。
                            ProcessAndApplyFanSpeed(FanType.CPU, cpuRelease, cpuAttack, configChanged);
                            ProcessAndApplyFanSpeed(FanType.GPU, gpuRelease, gpuAttack, configChanged);
                        }
                    }

                    Task.Delay(IntervalMs, token).Wait(token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.Error($"ControlLoop Error: {ex.Message}");
                    Thread.Sleep(2000);
                }
            }
        }
        finally
        {
            _isRunning = false;
            Logger.Info("Auto Fan Control stopped.");
        }
    }
    
    /// <summary>GPU 读不到温度时的回退值: 慢跟踪值(它会随时间收敛到真实温度, 不是冻结值)。</summary>
    private float GetReleaseTemp(FanType type)
    {
        lock (_states)
        {
            var t = _states[type].ReleaseTemp;
            return t < 0 ? 0f : t;
        }
    }

    /// <summary>
    /// 一次控制循环里同时推进快/慢两个温度跟踪器, 返回 (降温值, 升温值)。
    ///
    /// 为什么是两个: 单一跟踪值无法同时满足"真实升温要跟得上"和"温度回落要多保持" ——
    /// 调快则抖动复发, 调慢则真实升温时掉队。拆开后, 快跟踪器只负责升速(追得上),
    /// 慢跟踪器只负责降速(退得慢), 两个方向互不牵制。
    /// 注意两个跟踪器自身都是对称的: 不对称性只由 ProcessAndApplyFanSpeed 里的两个门槛提供。
    /// </summary>
    private (float Release, float Attack) UpdateTrackers(FanType type, float rawTemp, double elapsedS)
    {
        FanState state;
        lock (_states) { state = _states[type]; }

        if (state.ReleaseTemp < 0)
        {
            state.ReleaseTemp = rawTemp;
            state.AttackTemp = rawTemp;
        }
        else
        {
            // 一阶低通, 系数由时间常数换算: 采样周期相对时间常数很小时 a ≈ dt/τ。
            // dt 用真实经过时间而不是标称 1000ms —— 循环里还有两次 WMI 读取,
            // 实际周期会漂, 用标称值会让时间常数随负载变化。
            // 两个跟踪器都是双向一阶低通, 区别只在时间常数 —— 这是刻意的:
            // 曾试过让慢跟踪器走"只升不降的包络"(温度下降时按固定速率衰减), 结论是更差:
            // 它不跟随真实温度回落到新水平, 风扇长期停在比曲线要求更高的转速上,
            // 离线重放里散热赤字反而更大。真正负责"保持高转速"的是两个门槛, 不是跟踪器本身。
            var dt = (float)Math.Clamp(elapsedS, 0.02, 5.0);
            var aAttack = Math.Clamp(dt / AttackTimeConstantS, 0f, 1f);
            var aRelease = Math.Clamp(dt / ReleaseTimeConstantS, 0f, 1f);
            state.AttackTemp += aAttack * (rawTemp - state.AttackTemp);
            state.ReleaseTemp += aRelease * (rawTemp - state.ReleaseTemp);
        }

        return (state.ReleaseTemp, state.AttackTemp);
    }
    /// <summary>
    /// 决定这一次循环要不要写硬件, 要写就写哪一个转速。
    ///
    /// 规则(顺序即优先级):
    ///   1) 升速: 快跟踪值比锚点高出 RiseGateC 就写, 目标取快跟踪值对应的曲线点。
    ///      升速不受斜坡限制 —— 真升温必须追得上, 安全优先于安静。
    ///   2) 降速: 降温跟踪值比锚点低 FallGateC 才**进入降速段**; 进入之后每秒最多退一格
    ///      (ReleaseRequestByte), 一直退到当前温度对应的曲线目标为止。
    ///      只走请求值、且只在请求值低于硬件实际值时才写 —— 绝不用原始目标直接写硬件:
    ///      挂起期间缓存的目标会与硬件实际值反向, 一恢复调整就会把转速写反(离线重放抓到过)。
    ///   3) 两个门槛都不满足且不在降速段时不写硬件, 并把请求值收敛到硬件实际值。
    /// 不灵敏带直接以温度为锚点, 因此与曲线陡峭程度无关(旧实现在转速域设死区, 曲线一改就失效)。
    /// </summary>
    private void ProcessAndApplyFanSpeed(
        FanType type, float releaseTemp, float attackTemp, bool configChanged)
    {
        FanState state;
        lock (_states) { state = _states[type]; }

        // 冷启动: 直接落到曲线值, 不做渐变 —— 开机的第一秒没有历史可言。
        if (state.LastAppliedByte < 0)
        {
            var initial = Math.Clamp(CalculateFanSpeed(releaseTemp, type), MIN_FAN_BYTE, MAX_FAN_BYTE);
            ApplyFanSpeed(type, initial, releaseTemp, releaseTemp);
            return;
        }

        var releaseTarget = CalculateFanSpeed(releaseTemp, type);
        var anchor = state.LastDecisionTemp;
        var newByte = state.LastAppliedByte;
        // 本拍查曲线用的是哪个温度。降速段用慢跟踪值, 升速段用快跟踪值 ——
        // 两者在升温过程中能差好几度, 日志必须把它写出来, 否则"日志温度 80℃ 却给了 4500 RPM"
        // 看上去就是"曲线不生效"(实际是快跟踪值已经到 86℃)。
        var curveTemp = releaseTemp;

        if (configChanged)
        {
            // 配置刚被改过(曲线页拖动即存盘): **当拍**就按新配置重算一次, 不等两个门槛。
            // 为什么必须这样: 温度平稳时升速门槛要看"升 3℃"、降速门槛要看"降 8℃", 两个都不满足,
            // 旧实现可以几分钟不写一次硬件 —— 用户在曲线页把点拖下去或拖上来, 看到的是"毫无反应"。
            // 这是"曲线设定不生效"里最直接的一条(2026-10-06 日志: 20:39:44~20:42:52 三分钟里
            // 用户正在编辑曲线, 而控制循环一次都没写过硬件)。
            // 目标取**快**跟踪值对应的曲线点, 与升速分支同一口径 —— 不用滞后的慢跟踪值把转速
            // 压过头。写不写仍由下面"值真的变了才写"统一判定, 安全下限也照旧叠加。
            newByte = Math.Clamp(CalculateFanSpeed(attackTemp, type), MIN_FAN_BYTE, MAX_FAN_BYTE);
            curveTemp = attackTemp;
            state.Descending = false;
        }
        else if (attackTemp - anchor >= RiseGateC)
        {
            // 升速: 目标**直接取快跟踪值**。这一条是保证"风扇至少不低于曲线要求"的关键:
            // 转速由慢跟踪值主导会让风扇长期欠冷(离线重放实测进入负载起初 19 分钟转速比
            // 曲线要求低 400~900 RPM)。升速一旦发生, 降速段立刻结束。
            newByte = Math.Max(
                Math.Clamp(CalculateFanSpeed(attackTemp, type), MIN_FAN_BYTE, MAX_FAN_BYTE),
                state.LastAppliedByte);
            curveTemp = attackTemp;
            state.Descending = false;
        }
        else
        {
            // 降速段的**入口**有两条判据, 满足其一即可(所以"进入高转速后即使温度下降也保持更久"):
            //   a) 慢跟踪值比上次决策点低一个门槛 —— 原有的温度域不灵敏带;
            //   b) **偏离存活期**: 转速持续高出当前曲线要求 ExcessReleaseBytes 以上达
            //      ExcessReleaseSustainMs —— 见下面注释, 这是 2026-10-06 补的那条。
            if (anchor - releaseTemp >= FallGateC || InSustainedExcess(state, releaseTarget))
                state.Descending = true;

            if (state.Descending)
            {
                // 降速段的**执行**: 从"不高于硬件实际值"起步, 每秒最多退一格, 且不低于
                // 当前温度对应的曲线目标。这里不能要求本拍也满足降温门槛 —— 每次写出都会
                // 刷新锚点(ApplyFanSpeed), 那样每退一格都要再等一个 FallGateC 的温度,
                // 实测退化成"每 8℃ 才降 100 RPM"(2026-10-06 日志: 86.0℃/5100 → 77.8℃/5000
                // → 69.8℃/4900 → 61.8℃/4800), 用户看到的就是"曲线设了也不生效"。
                var from = Math.Min(state.ReleaseRequestByte, state.LastAppliedByte);
                state.ReleaseRequestByte = Math.Max(
                    releaseTarget,
                    Math.Max(from - MaxRampDownBytePerSec, MIN_FAN_BYTE));

                // 只在请求值真的低于硬件实际值时才写: 温度回升时请求值会被曲线目标顶高,
                // 那就什么都不做, 绝不拿一个已经反向的请求值去写硬件。
                if (state.ReleaseRequestByte < state.LastAppliedByte)
                    newByte = state.ReleaseRequestByte;
            }
        }

        // 安全下限: 绕过不灵敏带的硬地板。上面的闩锁负责"平时不动", 这里负责"到了就必须动"。
        // 用快跟踪值判断 —— 它追得上升温; 若用慢跟踪值, 下限会比真实温度晚一拍。
        // 退出要低 2℃: 否则温度在阈值上下抖动时下限反复进出, 转速跟着反复跳。
        newByte = ApplySafetyFloor(type, attackTemp, newByte);
        // 安全下限表之后仍要压一次: 它给出的是"不低于"(88℃→4500 之类), 与封顶的
        // "不高于"是两条相反的约束。用户选的是绝对封顶, 于是后者胜 —— 这一行就是
        // "温度到了 98℃ 也不会突破上限"的实现点, 也是本功能唯一的保命换噪音之处。
        newByte = ApplyCeiling(newByte);

        if (newByte == state.LastAppliedByte)
        {
            // 不灵敏带内不写硬件, 但把请求值收敛到硬件实际值 —— 否则"挂起期间累计的
            // 目标差"会在恢复调整的那一刻被一次性补写出去。
            state.ReleaseRequestByte = state.LastAppliedByte;
            return;
        }

        ApplyFanSpeed(type, newByte, releaseTemp, curveTemp);
    }

    /// <summary>安全下限。温度到阈值就锁住最低转速, 不受不灵敏带与降速限速约束。</summary>
    private int ApplySafetyFloor(FanType type, float attackTemp, int newByte)
    {
        var table = FloorTableFor(CurrentTier());
        var floor = 0;
        int applied;
        lock (_states) { applied = _states[type].LastAppliedByte; }

        // 进入: 取所有已越过阈值里最高的一档
        foreach (var (tempC, b) in table)
            if (attackTemp >= tempC && b > floor) floor = b;

        // 保持: 已在生效的下限, 要回落到「阈值 − 2℃」以下才解除, 避免阈值附近反复进出
        foreach (var (tempC, b) in table)
            if (b <= applied && attackTemp >= tempC - FloorReleaseC && b > floor) floor = b;

        return floor > newByte ? Math.Min(floor, MAX_FAN_BYTE) : newByte;
    }

    /// <summary>
    /// 唯一的硬件写入点。写入成功后刷新决策温度锚点, 不灵敏带因此重新起算。
    /// </summary>
    /// <param name="decisionTemp">决策锚点(慢跟踪值) —— 也是日志里的 "Temp" 字段, 回放工具按它读。</param>
    /// <param name="curveTemp">本拍查曲线实际使用的温度。与锚点不同时(升速段)附在日志尾部,
    /// 让"日志温度 vs 实际给转"可核对 —— 缺了这一段, 升速段看上去就像曲线没生效。</param>
    private void ApplyFanSpeed(FanType type, int speedByte, float decisionTemp, float curveTemp)
    {
        var rpm = speedByte * RPM_UNIT_DIVISOR;
        var curveNote = Math.Abs(curveTemp - decisionTemp) >= 0.5f
            ? $" | 查表温度: {curveTemp:F1}°C"
            : "";
        var ok = type == FanType.CPU
            ? Bridge.Instance.Fan.CpuFanSetSpeed((byte)speedByte)
            : Bridge.Instance.Fan.GpuFanSetSpeed((byte)speedByte);
        if (!ok)
        {
            // 写失败: 锚点与 LastAppliedByte 都不能前进 —— 不灵敏带会以为硬件已经是这个值,
            // 于是既不再重试、也不允许降速。下一拍按当前温度重新判定。
            LogWriteFailure(type, rpm);
            return;
        }

        if (type == FanType.CPU)
            Logger.Info($"CPU Temp: {decisionTemp:F1}°C | CPU Fan Applied: {rpm} RPM{curveNote}");
        else
            Logger.Info($"GPU Temp: {decisionTemp:F1}°C | GPU Fan Applied: {rpm} RPM{curveNote}");

        lock (_states)
        {
            var state = _states[type];
            state.LastDecisionTemp = decisionTemp;
            state.LastAppliedByte = speedByte;
            state.ReleaseRequestByte = speedByte;
        }
    }

    /// <summary>
    /// 风扇写入失败的告警。按风扇节流: 控制环每拍都会重试, 不节流会每秒刷一条。
    /// 安全事件按日志约定记 WARN 及以上。
    /// </summary>
    private void LogWriteFailure(FanType type, int rpm)
    {
        var now = Environment.TickCount64;
        lock (_lastWriteFailLogMs)
        {
            if (_lastWriteFailLogMs.TryGetValue(type, out var last) &&
                now - last < WriteFailLogIntervalMs)
                return;
            _lastWriteFailLogMs[type] = now;
        }

        var which = type == FanType.CPU ? "CPU" : "GPU";
        Logger.Warn($"{which} 风扇转速 {rpm} RPM 写入 EC 失败, 本拍不计入已应用状态" +
                    "(详见 EC 护栏日志); 下一拍会重新判定并重试");
    }
    /// <summary>
    /// 风扇配置指纹 —— 只覆盖控制律真正读到的项(两条曲线 / 噪音档 / 合并开关 / 两个时间常数 / 控制律开关)。
    /// 不用求稳定哈希: 它只用于"有没有变"的一次相等比较, 拼字符串最直白、也最难写错。
    /// 改日志级别、GPU 参数之类的保存不会改动这个指纹, 因此不会引起多余的风扇写入。
    /// ServoMode 进指纹: 切律当拍要重算一次目标(伺服分支的 configChanged 处理)。
    /// </summary>
    private static string FanConfigFingerprint()
    {
        var fan = Bridge.Instance.Config.Fan;
        var sb = new StringBuilder();
        sb.Append(fan.NoiseTolerance).Append('|')
            .Append(fan.FanCurveMerge ? '1' : '0').Append('|')
            .Append(fan.TempAttackS).Append('|')
            .Append(fan.TempReleaseS).Append('|')
            .Append(fan.ServoMode ? '1' : '0').Append('|')
            // 封顶开关与上限值进指纹: 拖动上限滑块要当拍就夹紧/放开, 不用等两个温度门槛
            .Append(fan.CeilingEnabled ? '1' : '0').Append('|')
            .Append(fan.RpmCap).Append('|');
        foreach (var p in fan.CpuFanCurve ?? new List<FanPoint>())
            sb.Append(p.temp).Append(':').Append(p.speed).Append(',');
        sb.Append(';');
        foreach (var p in fan.GpuFanCurve ?? new List<FanPoint>())
            sb.Append(p.temp).Append(':').Append(p.speed).Append(',');
        return sb.ToString();
    }

    /// <summary>按温度查曲线换成转速格数。曲线缺失时退回最低转速而不是 25 格(2500)。</summary>
    private static int CalculateFanSpeed(float currentTemp, FanType type)
    {
        var config = Bridge.Instance.Config.Fan;
        List<FanPoint> configPoints = type == FanType.CPU ? config.CpuFanCurve : config.GpuFanCurve;
        if (configPoints == null || configPoints.Count == 0)
            return MIN_FAN_BYTE;
            
        var sortedPoints = configPoints.OrderBy(p => p.temp).ToList();
        double targetRpm;
        if (currentTemp <= sortedPoints.First().temp)
        {
            targetRpm = sortedPoints.First().speed;
        }
        else if (currentTemp >= sortedPoints.Last().temp)
        {
            targetRpm = sortedPoints.Last().speed;
        }
        else
        {
            targetRpm = sortedPoints.First().speed;
            for (int i = 0; i < sortedPoints.Count - 1; i++)
            {
                var p1 = sortedPoints[i];
                var p2 = sortedPoints[i + 1];

                if (currentTemp >= p1.temp && currentTemp <= p2.temp)
                {
                    // 手改 config.yaml 可能造出重复或倒序的温度点: 分母为 0 会算出 NaN, 而
                    // (int)Math.Round(NaN) 是 ECMA 未定义行为(x64 上落到 int.MinValue → 被 Clamp
                    // 成最低转速 1500, 风扇会毫无理由地掉下来)。跳过退化段即可。
                    if (p2.temp <= p1.temp) continue;
                    double ratio = (currentTemp - p1.temp) / (double)(p2.temp - p1.temp);
                    targetRpm = p1.speed + (p2.speed - p1.speed) * ratio;
                    break;
                }
            }
        }
        // 噪音档位在这里生效: 缩放曲线输出。安静档把全程转速压低约 15%, 强冷档抬高 12%。
        // 放在查表之后再缩放(而不是把温度偏移后查表), 因为曲线是分段线性的, 温度偏移会
        // 让"膝盖"的位置跟着移动, 反而破坏原本标定过的形状。
        var scaledRpm = targetRpm * CurveScaleFor(CurrentTier());
        int targetByte = (int)Math.Round(scaledRpm / RPM_UNIT_DIVISOR);
        // 封顶在查表这一层就生效: 升速目标 / 降速目标 / 冷启动落点一次性受限,
        // 后面各分支不必各自记得再压一次。安全下限表给出的是相反的约束("不低于"),
        // 在 ProcessAndApplyFanSpeed 里另有一步处理。
        return ApplyCeiling(Math.Clamp(targetByte, MIN_FAN_BYTE, MAX_FAN_BYTE));
    }

    /// <summary>
    /// 偏离存活期: 转速是否已经"长期高于当前曲线要求"。是则允许进入降速段。
    ///
    /// 为什么需要它(2026-10-06): 升速目标取**快**跟踪值, 降速锚点却是**慢**跟踪值。
    /// 10 秒尖峰能让快跟踪值冲到 93.6℃ → 5600 RPM, 而慢跟踪值只到 ~87℃; 温度回到 86℃ 平住
    /// 之后 anchor 也停在 86℃, "比锚点低 FallGateC(8℃)"永远不成立 —— 风扇会**永久**高出曲线
    /// 1200 RPM, 模型里 900 秒一次硬件都不写。那正是用户说的"在设定温度区间给不出对应转速"。
    /// 先试过的"把当前转速反查成温度再比门槛"方案, 在 95℃ 尖峰下只有 7.6℃ < 8℃, 盖不住这个
    /// 最常见的尖峰高度, 故改成"偏离幅度 + 持续时间"这一条。
    ///
    /// 口径说明(免得被 AGENTS.md 那条"不要在转速域设死区"误伤): 这不是死区, 不做抖动抑制 ——
    /// 抖动由温度域不灵敏带负责; 这里量的是"风扇比曲线要求吵多少"(以 RPM 计, 因为用户听到的
    /// 就是 RPM 差), 且要求**持续**超限, 瞬时尖峰不受影响。它只可能让转速更早降下来, 不可能
    /// 让它升上去, 所以不引入新的过温风险; 过温兜底仍是安全下限表 + 98℃/10s 看门狗。
    /// 调参口径: 8 格 = 800 RPM、持续 60 秒。想更贴近曲线就调小, 想更"保持"就调大。
    /// </summary>
    private static bool InSustainedExcess(FanState state, int releaseTarget)
    {
        if (state.LastAppliedByte - releaseTarget < ExcessReleaseBytes)
        {
            state.ExcessSinceMs = 0;
            return false;
        }

        var nowMs = Environment.TickCount64;
        if (state.ExcessSinceMs == 0)
        {
            state.ExcessSinceMs = nowMs;
            return false;
        }

        return nowMs - state.ExcessSinceMs >= ExcessReleaseSustainMs;
    }

    public void Dispose()
    {
        // 循环没停下来时不能释放 CancellationTokenSource: 它还在被 Task.Delay 使用。
        if (Stop().Success)
            _cts?.Dispose();
    }
}
