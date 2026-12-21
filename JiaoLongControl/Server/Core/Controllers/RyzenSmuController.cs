using System.Runtime.InteropServices;
using Microsoft.Win32;
using JiaoLongControl.Server.Core.Drivers;
using JiaoLongControl.Server.Core.Services;
using JiaoLongControl.Server.Core.Utils;

namespace JiaoLongControl.Server.Core.Controllers;

public enum RyzenSmuFamily
{
    AM5_V1,         // Dragon Range 
    FP7_FP8,        // Rembrandt / Phoenix / HawkPoint
    FP7_FP8_Strix,  // Strix Point / Krackan Point / Strix Halo 
    FP6             // Cezanne / Lucienne / Renoir
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public class RyzenSmuController : PawnIO 
{
    public RyzenSmuFamily CurrentFamily { get; set; } = RyzenSmuFamily.AM5_V1;

    public RyzenSmuController()
    {
        try
        {
            string cpuName = GetCpuNameFast();
            if (string.IsNullOrWhiteSpace(cpuName))
            {
                using var searcher = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
                foreach (System.Management.ManagementObject obj in searcher.Get())
                {
                    cpuName = obj["Name"]?.ToString() ?? "";
                    break;
                }
            }

            if (cpuName.Contains("7945") || cpuName.Contains("7845") || cpuName.Contains("7745"))
                CurrentFamily = RyzenSmuFamily.AM5_V1;
            else if (cpuName.Contains("HX 370") || cpuName.Contains("AI 9") || cpuName.Contains("AI 7") || cpuName.Contains("365") || cpuName.Contains("370") || cpuName.Contains("Strix"))
                CurrentFamily = RyzenSmuFamily.FP7_FP8_Strix;
            else if (cpuName.Contains("7735") || cpuName.Contains("6800") || cpuName.Contains("6900") || cpuName.Contains("7840") || cpuName.Contains("7940") || cpuName.Contains("8840") || cpuName.Contains("8845"))
                CurrentFamily = RyzenSmuFamily.FP7_FP8;
            else if (cpuName.Contains("5800") || cpuName.Contains("5900") || cpuName.Contains("5600") || cpuName.Contains("4800") || cpuName.Contains("4600"))
                CurrentFamily = RyzenSmuFamily.FP6;
            else
                CurrentFamily = RyzenSmuFamily.AM5_V1;
        }
        catch { }
    }

    private static string GetCpuNameFast()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return key?.GetValue("ProcessorNameString")?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private CommandResult Send(uint cmd, uint arg, bool isMp1, string name)
    {
        uint addrMsg, addrRsp, addrArg;

        switch (CurrentFamily)
        {
            case RyzenSmuFamily.FP6:
                addrMsg = isMp1 ? 0x3B10528u : 0x03B10A20u;
                addrRsp = isMp1 ? 0x3B10564u : 0x03B10A80u;
                addrArg = isMp1 ? 0x3B10998u : 0x03B10A88u;
                break;
            case RyzenSmuFamily.FP7_FP8:
                addrMsg = isMp1 ? 0x3B10528u : 0x03B10A20u;
                addrRsp = isMp1 ? 0x3B10578u : 0x03B10A80u;
                addrArg = isMp1 ? 0x3B10998u : 0x03B10A88u;
                break;
            case RyzenSmuFamily.FP7_FP8_Strix:
                addrMsg = isMp1 ? 0x3B10928u : 0x03B10A20u;
                addrRsp = isMp1 ? 0x3B10978u : 0x03B10A80u;
                addrArg = isMp1 ? 0x3B10998u : 0x03B10A88u;
                break;
            case RyzenSmuFamily.AM5_V1:
            default:
                addrMsg = isMp1 ? 0x3B10530u : 0x03B10524u;
                addrRsp = isMp1 ? 0x3B1057Cu : 0x03B10570u;
                addrArg = isMp1 ? 0x3B109C4u : 0x03B10A40u;
                break;
        }

        try
        {
            uint rsp = 0;
            for (int i = 0; i < 8096; ++i)
            {
                rsp = (uint)Execute("ioctl_read_smu_register", new ulong[] { addrRsp }, 1)[0];
                if (rsp != 0) break;
            }
            if (rsp == 0) return new CommandResult(false, $"{name} 设置失败: SMU 忙碌超时");
            
            Execute("ioctl_write_smu_register", new ulong[] { addrRsp, 0 }, 0);
            
            // 写入主要参数
            Execute("ioctl_write_smu_register", new ulong[] { addrArg, arg }, 0);
            // 清空其余 5 个参数槽，确保无脏数据
            for (uint i = 1; i < 6; i++)
            {
                Execute("ioctl_write_smu_register", new ulong[] { addrArg + (i * 4), 0 }, 0);
            }

            Execute("ioctl_write_smu_register", new ulong[] { addrMsg, cmd }, 0);
            
            rsp = 0;
            for (int i = 0; i < 8096; ++i)
            {
                rsp = (uint)Execute("ioctl_read_smu_register", new ulong[] { addrRsp }, 1)[0];
                if (rsp != 0) break;
            }
            
            if (rsp == 0) return new CommandResult(false, $"{name} 设置失败: SMU 响应超时");
            if (rsp == 1) return new CommandResult(true, $"{name} 设置成功");
            if (rsp == 0xFD) return new CommandResult(false, $"{name} 设置失败: 条件不满足");
            if (rsp == 0xFC) return new CommandResult(false, $"{name} 设置失败: 指令被拒绝(繁忙)");
            if (rsp == 0xFE) return new CommandResult(false, $"{name} 设置失败: 未知指令");

            return new CommandResult(false, $"{name} 设置失败: SMU 错误码 0x{rsp:X}");
        }
        catch (Exception ex)
        {
            return new CommandResult(false, $"{name} 设置失败: 底层驱动异常 {ex.Message}");
        }
    }

    private static CommandResult? RejectIfBlocked(string key, double value) =>
        SmuWriteGate.TryValidate(key, value, out var reason)
            ? null
            : new CommandResult(false, reason ?? "写入被闸门拒绝");

    private CommandResult TrySend(uint arg, string name, params (uint cmd, bool isMp1)[] commands)
    {
        CommandResult? lastResult = null;
        foreach (var (cmd, isMp1) in commands)
        {
            lastResult = Send(cmd, arg, isMp1, name);
            if (lastResult.Success)
            {
                return lastResult;
            }
        }
        return lastResult ?? new CommandResult(false, $"{name} 设置失败: 无可用指令");
    }

    #region (Power Limits - PPT)
    public CommandResult SetStapmLimit(double watts)
    {
        if (RejectIfBlocked("StapmLimit", watts) is { } blocked) return blocked;
        uint arg = (uint)(watts * 1000);
        return CurrentFamily switch {
            RyzenSmuFamily.FP6 => TrySend(arg, "STAPM Limit", (0x14, true), (0x31, false)),
            RyzenSmuFamily.FP7_FP8 => TrySend(arg, "STAPM Limit", (0x14, true), (0x31, false)),
            RyzenSmuFamily.FP7_FP8_Strix => TrySend(arg, "STAPM Limit", (0x14, true), (0x31, false)),
            _ => TrySend(arg, "STAPM Limit", (0x4F, true))
        };
    }

    public CommandResult SetStapmTime(uint seconds)
    {
        if (RejectIfBlocked("StapmTime", seconds) is { } blocked) return blocked;
        return CurrentFamily switch {
            RyzenSmuFamily.FP6 => TrySend(seconds, "STAPM Time", (0x18, true), (0x36, false)),
            RyzenSmuFamily.FP7_FP8 => TrySend(seconds, "STAPM Time", (0x18, true), (0x36, false)),
            RyzenSmuFamily.FP7_FP8_Strix => TrySend(seconds, "STAPM Time", (0x18, true), (0x36, false)),
            _ => TrySend(seconds, "STAPM Time", (0x53, true))
        };
    }

    public CommandResult SetFastLimit(double watts)
    {
        if (RejectIfBlocked("FastLimit", watts) is { } blocked) return blocked;
        uint arg = (uint)(watts * 1000);
        return CurrentFamily switch {
            RyzenSmuFamily.FP6 => TrySend(arg, "Fast Limit", (0x15, true), (0x32, false)),
            RyzenSmuFamily.FP7_FP8 => TrySend(arg, "Fast Limit", (0x15, true), (0x32, false)),
            RyzenSmuFamily.FP7_FP8_Strix => TrySend(arg, "Fast Limit", (0x15, true), (0x32, false)),
            _ => TrySend(arg, "Fast Limit", (0x3E, true))
        };
    }

    public CommandResult SetSlowLimit(double watts)
    {
        if (RejectIfBlocked("SlowLimit", watts) is { } blocked) return blocked;
        uint arg = (uint)(watts * 1000);
        return CurrentFamily switch {
            RyzenSmuFamily.FP6 => TrySend(arg, "Slow Limit", (0x16, true), (0x33, false)),
            RyzenSmuFamily.FP7_FP8 => TrySend(arg, "Slow Limit", (0x16, true), (0x33, false)),
            RyzenSmuFamily.FP7_FP8_Strix => TrySend(arg, "Slow Limit", (0x16, true), (0x33, false)),
            _ => TrySend(arg, "Slow Limit", (0x5F, true), (0xCB, false))
        };
    }

    public CommandResult SetSlowTime(uint seconds)
    {
        if (RejectIfBlocked("SlowTime", seconds) is { } blocked) return blocked;
        return CurrentFamily switch {
            RyzenSmuFamily.FP6 => TrySend(seconds, "Slow Time", (0x17, true), (0x35, false)),
            RyzenSmuFamily.FP7_FP8 => TrySend(seconds, "Slow Time", (0x17, true), (0x35, false)),
            RyzenSmuFamily.FP7_FP8_Strix => TrySend(seconds, "Slow Time", (0x17, true), (0x35, false)),
            _ => TrySend(seconds, "Slow Time", (0x60, true))
        };
    }

    public CommandResult SetPptLimitRsmu(double watts)
    {
        if (RejectIfBlocked("PptLimitRsmu", watts) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x33u, 
            RyzenSmuFamily.FP7_FP8 => 0x31u, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x31u, 
            _ => 0x56u 
        };
        return Send(cmd, (uint)(watts * 1000), false, "PPT Limit (RSMU)");
    }
    #endregion

    #region (Current & Temp Limits)
    public CommandResult SetVrmCurrentMp1(uint milliamps)
    {
        if (RejectIfBlocked("VrmCurrentMp1", milliamps) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x1Au, 
            RyzenSmuFamily.FP7_FP8 => 0x1Au, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x1Au, 
            _ => 0x3Cu 
        };
        return Send(cmd, milliamps, true, "VRM Current (MP1)");
    }

    public CommandResult SetVrmCurrentRsmu(uint milliamps)
    {
        if (RejectIfBlocked("VrmCurrentRsmu", milliamps) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x38u, 
            RyzenSmuFamily.FP7_FP8 => 0x38u, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x38u, 
            _ => 0x57u 
        };
        return Send(cmd, milliamps, false, "VRM Current (RSMU)");
    }

    public CommandResult SetEdcLimitMp1(uint milliamps)
    {
        if (RejectIfBlocked("EdcLimitMp1", milliamps) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x1Cu, 
            RyzenSmuFamily.FP7_FP8 => 0x1Cu, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x1Cu, 
            _ => 0x3Du 
        };
        return Send(cmd, milliamps, true, "EDC Limit (MP1)");
    }

    public CommandResult SetEdcLimitRsmu(uint milliamps)
    {
        if (RejectIfBlocked("EdcLimitRsmu", milliamps) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x3Au, 
            RyzenSmuFamily.FP7_FP8 => 0x3Au, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x3Au, 
            _ => 0x58u 
        };
        return Send(cmd, milliamps, false, "EDC Limit (RSMU)");
    }

    public CommandResult SetTempLimitMp1(uint celsius)
    {
        if (RejectIfBlocked("TempLimitMp1", celsius) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x19u, 
            RyzenSmuFamily.FP7_FP8 => 0x19u, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x19u, 
            _ => 0x3Fu 
        };
        return Send(cmd, celsius, true, "Temp Limit (MP1)");
    }

    public CommandResult SetTempLimitRsmu(uint celsius)
    {
        if (RejectIfBlocked("TempLimitRsmu", celsius) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x37u, 
            RyzenSmuFamily.FP7_FP8 => 0x37u, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x37u, 
            _ => 0x59u 
        };
        return Send(cmd, celsius, false, "Temp Limit (RSMU)");
    }
    #endregion

    #region (PBO & Overclocking)
    public CommandResult SetPboScalar(uint value)
    {
        if (RejectIfBlocked("PboScalar", value) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x3Fu, 
            RyzenSmuFamily.FP7_FP8 => 0x3Eu, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x3Eu, 
            _ => 0x5Bu 
        };
        return Send(cmd, value, false, "PBO Scalar");
    }

    public CommandResult SetOcClk(int mhz)
    {
        if (RejectIfBlocked("OcClk", mhz) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x19u, 
            RyzenSmuFamily.FP7_FP8 => 0x19u, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x19u, 
            _ => 0x5Fu 
        };
        return Send(cmd, (uint)mhz, false, "OC Clock");
    }

    public CommandResult SetPerCoreOcClk(uint coreIdx, uint mhz)
    {
        // arg = (coreIdx << 8) | (mhz & 0xFF)：& 0xFF 会把 >255 的值静默截断
        // （1000 → 232），写入的不是调用方看到的值 —— 超限必须先拒，不许变形。
        if (RejectIfBlocked("PerCoreOcClk", mhz) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x1Au, 
            RyzenSmuFamily.FP7_FP8 => 0x1Au, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x1Au, 
            _ => 0x60u 
        };
        return Send(cmd, (coreIdx << 8) | (mhz & 0xFF), false, "Per Core OC Clock");
    }

    public CommandResult SetOcVolt(uint millivolts)
    {
        if (RejectIfBlocked("OcVolt", millivolts) is { } blocked) return blocked;
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x1Bu, 
            RyzenSmuFamily.FP7_FP8 => 0x1Bu, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x1Bu, 
            _ => 0x61u 
        };
        return Send(cmd, millivolts, false, "OC Voltage");
    }

    public CommandResult EnableOc()
    {
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x17u, 
            RyzenSmuFamily.FP7_FP8 => 0x17u, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x17u, 
            _ => 0x5Du 
        };
        return Send(cmd, 0, false, "Enable OC Mode");
    }

    public CommandResult DisableOc()
    {
        uint cmd = CurrentFamily switch { 
            RyzenSmuFamily.FP6 => 0x18u, 
            RyzenSmuFamily.FP7_FP8 => 0x18u, 
            RyzenSmuFamily.FP7_FP8_Strix => 0x18u, 
            _ => 0x5Eu 
        };
        return Send(cmd, 0, false, "Disable OC Mode");
    }
    #endregion

    #region (Curve Optimizer)
    /// Curve Optimizer 允许范围: -30(最大降压) ~ 0(不偏移)。
    /// 负值过大只会导致不稳定(卡顿/WHEA/开不了机), 不损伤硬件;
    /// 正值是加压, 会推高发热与电迁移风险, 而笔记本受散热与功耗墙限制并无收益 —— 故禁止正值。
    public const int CurveOptimizerMin = -30;
    public const int CurveOptimizerMax = 0;

    public CommandResult SetCurveOptimizerAll(int value)
    {
        if (RejectIfBlocked("CurveOptimizerAll", value) is { } blocked) return blocked;

        uint arg = (uint)value & 0xFFFFFu;
        return CurrentFamily switch {
            RyzenSmuFamily.FP6 => TrySend(arg, "Curve Optimizer All", (0x55, true), (0xB1, false)),
            RyzenSmuFamily.FP7_FP8 => TrySend(arg, "Curve Optimizer All", (0x4C, true), (0x5D, false)),
            RyzenSmuFamily.FP7_FP8_Strix => TrySend(arg, "Curve Optimizer All", (0x4C, true), (0x5D, false)),
            _ => TrySend(arg, "Curve Optimizer All", (0x36, true), (0x07, false))
        };
    }

    public CommandResult SetCurveOptimizerPerCore(uint coreIdx, int value)
    {
        if (value < CurveOptimizerMin || value > CurveOptimizerMax)
            return new CommandResult(false,
                $"核心 {coreIdx} 电压偏移 {value} 超出允许范围 ({CurveOptimizerMin} ~ {CurveOptimizerMax})：仅允许降压，不允许加压");

        uint coValue = (uint)value & 0xFFFFFu;
        uint arg = (coreIdx << 20) | coValue;
        return CurrentFamily switch {
            RyzenSmuFamily.FP6 => TrySend(arg, $"Curve Optimizer Core {coreIdx}", (0x54, true), (0x52, false)),
            RyzenSmuFamily.FP7_FP8 => TrySend(arg, $"Curve Optimizer Core {coreIdx}", (0x4B, true), (0x53, false)),
            RyzenSmuFamily.FP7_FP8_Strix => TrySend(arg, $"Curve Optimizer Core {coreIdx}", (0x4B, true), (0x53, false)),
            _ => TrySend(arg, $"Curve Optimizer Core {coreIdx}", (0x35, true), (0x06, false))
        };
    }
    #endregion

    #region (Power Telemetry)
    private static LibreHardwareMonitor.Hardware.Computer? _lhmComputer;
    private static readonly object _lhmLock = new();
    /// <summary>宿主侧上界：遥测同时只允许 1 个在途，拒绝叠加（v4 §7.3）。</summary>
    private static readonly SemaphoreSlim TelemetryGate = new(1, 1);
    
    private const uint MsrFidvidStatus = 0xC0010293;

    /// <summary>VID 采样核数：从全部逻辑核降为固定小样本，降低每次读取的亲和性切换开销。</summary>
    private const int VidSampleCores = 4;

    // [修复 B] 语义已从「全核最小值」变为「4 核均匀采样平均值」。
    // 这是有意的口径变化：VID 是随负载实时变化的瞬时量，不是体质指标；
    // 而 ProcessorCount 是逻辑核数，16C/32T 上 SMT 兄弟共享同一物理核的 VID，
    // 取 min 实际约等于「扫描瞬间最闲的那个核」—— 语义站不住，
    // 且它随负载漂移，UI 上的电压读数形状也跟着抖。
    // 改为在少数几个核上取平均：既稳定，也不再假装在测"最差核"。
    public double? GetCoreVoltage()
    {
        try
        {
            IntPtr thread = Native.Kernel32.GetCurrentThread();
            IntPtr originalMask = Native.Kernel32.SetThreadAffinityMask(thread, new IntPtr(unchecked((long)-1)));
            if (originalMask == IntPtr.Zero)
                return ReadVidVoltage();

            try
            {
                double voltsSum = 0;
                int validSamples = 0;
                int coreCount = Environment.ProcessorCount;

                // 采样核数 = min(固定样本数, 逻辑核数)：
                // ProcessorCount < VidSampleCores 的小核机器（2 核 / 单核）自动降到
                // 实际核数，不会重复采样同一个核。
                int sampleCount = Math.Min(VidSampleCores, coreCount);

                for (int i = 0; i < sampleCount; i++)
                {
                    // 算术均匀分布：i * coreCount / sampleCount（C# 整数除法截断），例：
                    //   32 核 → sample=4 → 0/8/16/24
                    //   16 核 → sample=4 → 0/4/8/12
                    //   12 核 → sample=4 → 0/3/6/9
                    //   6 核  → sample=4 → 0/1/3/4
                    //   2 核  → sample=2 → 0/1
                    //   1 核  → sample=1 → 0
                    // 越界证明：i ≤ sampleCount-1 ≤ coreCount-1，故
                    // i*coreCount/sampleCount < coreCount，整除后恒 ≤ coreCount-1，
                    // 亲和性位不会越过逻辑核数（也没有 step=0 的除零写法）。
                    // ⚠️ 不要改写成 `step = coreCount / sampleCount; i * step`：
                    // 它**不会越界**，但整除截断会让样本偏向低端并漏掉尾部
                    // （10 核 → 0/2/4/6，14 核 → 0/3/6/9，尾部 8/9、10~13 采不到），
                    // 采样就偏向了同一侧。`i * coreCount / sampleCount` 才能铺满整个区间。
                    int coreIdx = (int)((long)i * coreCount / sampleCount);

                    IntPtr prev = Native.Kernel32.SetThreadAffinityMask(thread, new IntPtr(1L << coreIdx));
                    if (prev == IntPtr.Zero)
                        continue; // 进程亲和性不允许该核心

                    double? volts = ReadVidVoltage();
                    if (volts.HasValue)
                    {
                        voltsSum += volts.Value;
                        validSamples++;
                    }
                }

                return validSamples > 0 ? voltsSum / validSamples : null;
            }
            finally
            {
                Native.Kernel32.SetThreadAffinityMask(thread, originalMask);
            }
        }
        catch
        {
            return null;
        }
    }

    private double? ReadVidVoltage()
    {
        try
        {
            ulong raw = ReadMsr(MsrFidvidStatus);

            // [修复 A] VID 位移修正：>> 6 改为 >> 14。
            // MSRC001_0293（MsrFidvidStatus = 0xC0010293，MSR_HARDWARE_PSTATE_STATUS）
            // 的位域布局为：
            //     CurCpuFid   [7:0]
            //     CurCpuDfsId [13:8]
            //     CurCpuVid   [21:14]   ← 电压标识在这里，所以位移是 14 不是 6
            //     CurHwPstate [24:22]
            // 位域出处：LibreHardwareMonitor 上游 Amd17Cpu.cs 的 Core.UpdateSensors()
            // 读同一个 MSR，取 (eax >> 14) & 0xff，换算式 vidStep = 0.00625、
            // vcc = 1.550 - vidStep * curCpuVid —— 与下面这两行逐字一致。
            // 旧实现的 (raw >> 6) & 0xFF 取的是 DfsId[13:8] + Fid[7:6] 的混合字段：
            // 它随主频档位跳变，与真实电压无关，读到的是伪值。0.4~1.8 的范围校验
            // 只能挡掉其中超过 184 的那部分（挡住就返回 null，回退 WMI/LHM，
            // 长期被回退路径掩盖），剩下落在区间内的伪值会静默当成真实电压显示。
            uint vid = (uint)((raw >> 14) & 0xFF);
            double volts = 1.550 - vid * 0.00625;
            return volts is >= 0.4 and <= 1.8 ? volts : null;
        }
        catch
        {
            return null;
        }
    }

    private static LibreHardwareMonitor.Hardware.Computer GetOrCreateLhm()
    {
        if (_lhmComputer != null) return _lhmComputer;
        lock (_lhmLock)
        {
            if (_lhmComputer != null) return _lhmComputer;
            var computer = new LibreHardwareMonitor.Hardware.Computer
            {
                IsCpuEnabled = true,
            };
            computer.Open();
            _lhmComputer = computer;
            return computer;
        }
    }

    private static void InvalidateLhm()
    {
        lock (_lhmLock)
        {
            try { _lhmComputer?.Close(); } catch { /* 损坏实例，丢弃 */ }
            _lhmComputer = null;
        }
    }

    public CommandResult GetSmuTelemetry()
    {
        if (!TelemetryGate.Wait(0))
            return new CommandResult(false, "遥测读取进行中，已跳过本轮");
        try
        {
            double ppt = 0;
            double? tdc = null;
            double? edc = null;
            double temp = 0;
            double freq = 0;
            double coreFreq = 0;
            double busFreq = 0;
            int usage = 0;
            try
            {
                LibreHardwareMonitor.Hardware.Computer computer;
                lock (_lhmLock)
                {
                    computer = GetOrCreateLhm();
                }

                foreach (var hardware in computer.Hardware)
                {
                    if (hardware.HardwareType != LibreHardwareMonitor.Hardware.HardwareType.Cpu)
                        continue;

                    lock (_lhmLock)
                    {
                        hardware.Update();
                    }

                    foreach (var sensor in hardware.Sensors)
                    {
                        if (sensor.Value == null) continue;
                        float val = sensor.Value.Value;

                        switch (sensor.SensorType)
                        {
                            case LibreHardwareMonitor.Hardware.SensorType.Power:
                                if (sensor.Name.Contains("Package") && ppt == 0)
                                    ppt = Math.Round(val, 1);
                                break;

                            case LibreHardwareMonitor.Hardware.SensorType.Current:
                                if (tdc == null && sensor.Name.Contains("TDC"))
                                    tdc = Math.Round(val, 1);
                                else if (edc == null && sensor.Name.Contains("EDC"))
                                    edc = Math.Round(val, 1);
                                break;

                            case LibreHardwareMonitor.Hardware.SensorType.Temperature:
                                if ((sensor.Name.Contains("Core") && sensor.Name.Contains("Max")) ||
                                     sensor.Name.Contains("Tctl") || sensor.Name.Contains("Tdie"))
                                {
                                    if (val > temp) temp = Math.Round(val, 1);
                                }
                                break;

                            case LibreHardwareMonitor.Hardware.SensorType.Frequency:
                                if (sensor.Name.Contains("Core #1"))
                                    coreFreq = Math.Round(val, 0);
                                else if (sensor.Name.Contains("Bus Speed"))
                                    busFreq = Math.Round(val, 0);
                                break;

                            case LibreHardwareMonitor.Hardware.SensorType.Load:
                                if (sensor.Name.Contains("Total"))
                                    usage = (int)Math.Round(val);
                                break;
                        }
                    }

                    // 优先用真实核心频率；只有 Core #1 读不到时才退回总线频率，
                    // 不再让后遍历到的 Bus Speed 覆盖已经读到的核心频率。
                    freq = coreFreq > 0 ? coreFreq : busFreq;

                    break;
                }
            }
            catch (Exception)
            {
                InvalidateLhm();
                try
                {
                    using var searcher = new System.Management.ManagementObjectSearcher(
                        @"root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
                    double maxTemp = 0;
                    foreach (System.Management.ManagementObject obj in searcher.Get())
                    {
                        uint raw = Convert.ToUInt32(obj["CurrentTemperature"]);
                        double t = (raw - 2732) / 10.0;
                        if (t > maxTemp) maxTemp = t;
                    }
                    temp = Math.Round(maxTemp, 1);
                }
                catch { }

                try
                {
                    using var freqCounter = new System.Diagnostics.PerformanceCounter(
                        "Processor Information", "% Processor Performance", "_Total");
                    freqCounter.NextValue();
                    System.Threading.Thread.Sleep(100);
                    float perfPct = freqCounter.NextValue();
                    using var wmi = new System.Management.ManagementObjectSearcher(
                        "SELECT MaxClockSpeed FROM Win32_Processor");
                    foreach (System.Management.ManagementObject obj in wmi.Get())
                    {
                        freq = Math.Round(perfPct / 100.0 * Convert.ToUInt32(obj["MaxClockSpeed"]), 0);
                        break;
                    }
                }
                catch { }

                try
                {
                    using var usageCounter = new System.Diagnostics.PerformanceCounter(
                        "Processor", "% Processor Time", "_Total");
                    usageCounter.NextValue();
                    System.Threading.Thread.Sleep(100);
                    usage = (int)Math.Round(usageCounter.NextValue());
                }
                catch { }
            }

            return new CommandResult(true, "获取成功", new
            {
                Ppt = ppt,
                Tdc = tdc,
                Edc = edc,
                Temp = temp,
                FreqMhz = (int)freq,
                Usage = usage,
            });
        }
        catch (Exception ex)
        {
            return new CommandResult(false, $"遥测读取失败: {ex.Message}");
        }
        finally
        {
            TelemetryGate.Release();
        }
    }
    #endregion
}
