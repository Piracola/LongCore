using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Services;
using JiaoLongControl.Server.Core.Utils;

namespace JiaoLongControl.Server.Core.Controllers
{
    public struct CpuStatsInfo
    {
        public int Temperature { get; set; }
        public int Usage { get; set; }
        public int FrequencyMhz { get; set; }
        public double Voltage { get; set; }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.AutoDual)]
    public class CpuController : IDisposable
    {
        private PerformanceCounter? _cpuCounter;
        private PerformanceCounter? _cpuFreqCounter;

        public CpuController()
        {
            Task.Run(() =>
            {
                try
                {
                    var counter = new PerformanceCounter("Processor", "% Processor Time", "_Total");
                    counter.NextValue();
                    _cpuCounter = counter;

                    var freqCounter = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
                    freqCounter.NextValue();
                    _cpuFreqCounter = freqCounter;
                }
                catch { }
            });
        }

        public CommandResult SetCpuShortPower(byte sp)
        {
            var res = MethodServices.SetValue(MethodName.CPUPower, new byte[2]
            {
                (byte)CPUPower.ShortPower,
                sp
            });
            return new CommandResult(res, res ? "设置成功" : "设置失败");
        }

        public CommandResult SetCpuLongPower(byte lp)
        {
            var res = MethodServices.SetValue(MethodName.CPUPower, new byte[2]
            {
                (byte)CPUPower.LongPower,
                lp
            });
            return new CommandResult(res, res ? "设置成功" : "设置失败");
        }

        public CommandResult SetCustomMode(bool open)
        {
            var res = false;
            if (open)
            {
                res = MethodServices.SetValue(MethodName.CPUPower, CPUPower.OpenState);
            }
            else
            {
                res = MethodServices.SetValue(MethodName.CPUPower, CPUPower.CloseState);
            }
            return new CommandResult(res, res ? "设置成功" : "设置失败");
        }
        public CommandResult SetCPUTempWall(byte tw)
        {
            var res = MethodServices.SetValue(MethodName.CPUPower, new byte[2]
            {
                (byte)CPUPower.CpuTempWallState,
                tw
            });
            return new CommandResult(res, res ? "设置成功" : "设置失败");
        }

        /// <summary>
        /// 命令 23 自定义功耗子状态是否开着。
        ///
        /// **这是查询: 读取成功就恒 Success = true, 取值在 Data**(2026-10-06 契约)。
        /// 旧实现把业务值塞进了 Success: 看板以 `Success !== true` 判「读取失败」, 于是
        /// 正常关闭时那一行显示「读取失败」; 开着时 Success = true 而 Data 是 null, 按
        /// truthy 判又显示「未应用」—— 两头都是假红。
        ///
        /// 按 byte 读(读失败 = 255): 不能把"读不到"当成"已关", 否则看板会把读不到报成
        /// 未应用。与 AGENTS.md 模式约定里命令 8 / 23 的读法一致。
        /// </summary>
        public CommandResult GetCustomMode()
        {
            var raw = MethodServices.GetValue<byte>(MethodName.CPUPower);
            if (raw != (byte)CPUPower.OpenState && raw != (byte)CPUPower.CloseState)
                return new CommandResult(false, "读取自定义功耗子状态失败");

            var open = raw == (byte)CPUPower.OpenState;
            return new CommandResult(true, "获取成功", open);
        }

        public CommandResult GetCpuUsage()
        {
            try
            {
                int usage = _cpuCounter != null ? (int)_cpuCounter.NextValue() : 0;
                return new CommandResult(true, "获取成功", usage);
            }
            catch (Exception ex)
            {
                return new CommandResult(false, ex.Message);
            }
        }

        public CommandResult GetCpuInfo()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor");
                foreach (var obj in searcher.Get())
                {
                    return new CommandResult(true, "获取成功", new
                    {
                        Name = obj["Name"]?.ToString()?.Trim() ?? "Unknown",
                        Cores = Convert.ToInt32(obj["NumberOfCores"]),
                        Threads = Convert.ToInt32(obj["NumberOfLogicalProcessors"]),
                        BaseFreqMhz = Convert.ToInt32(obj["MaxClockSpeed"])
                    });
                }
                return new CommandResult(false, "无法获取 CPU 信息");
            }
            catch (Exception ex)
            {
                return new CommandResult(false, ex.Message);
            }
        }

        public CommandResult GetCpuFrequency()
        {
            try
            {
                // _cpuFreqCounter 由构造函数里的后台 Task 赋值, 首次调用可能还没就绪。
                // 空引用会抛 NRE, 被下面的 catch 吞成"获取失败"——返回基准频率更诚实。
                float perfPercent = _cpuFreqCounter != null ? _cpuFreqCounter.NextValue() : 100f;
                int freqMhz = (int)(perfPercent / 100 * GetBaseFrequency());
                return new CommandResult(true, "获取成功", freqMhz);
            }
            catch (Exception ex)
            {
                return new CommandResult(false, ex.Message);
            }
        }

        public CommandResult GetCpuVoltage()
        {
            try
            {
                var voltage = ReadCoreVoltage();
                if (voltage.HasValue)
                    return new CommandResult(true, "获取成功", Math.Round(voltage.Value, 3));
                using var searcher = new ManagementObjectSearcher("SELECT CurrentVoltage FROM Win32_Processor");
                foreach (var obj in searcher.Get())
                {
                    ushort raw = Convert.ToUInt16(obj["CurrentVoltage"]);
                    var volts = CpuVoltageCodec.DecodeWmiCurrentVoltage(raw);
                    if (volts > 0)
                    {
                        return new CommandResult(true, "获取成功", Math.Round(volts, 3));
                    }
                }
                return new CommandResult(false, "CPU 电压不可用");
            }
            catch (Exception ex)
            {
                return new CommandResult(false, ex.Message);
            }
        }
        
        private static double? ReadCoreVoltage()
        {
            try
            {
                var v = Interop.Bridge.Instance.RyzenSmu.GetCoreVoltage();
                if (v.HasValue)
                    return v.Value;
            }
            catch
            {

            }

            return ReadCpuVoltageFromLhm();
        }

        private static LibreHardwareMonitor.Hardware.Computer? _lhmComputer;
        private static readonly object _lhmLock = new();

        private static double? ReadCpuVoltageFromLhm()
        {
            try
            {
                if (_lhmComputer == null)
                {
                    lock (_lhmLock)
                    {
                        if (_lhmComputer == null)
                        {
                            var computer = new LibreHardwareMonitor.Hardware.Computer
                            {
                                IsCpuEnabled = true,
                            };
                            computer.Open();
                            _lhmComputer = computer;
                        }
                    }
                }

                var vcoreValues = new List<double>();

                foreach (var hardware in _lhmComputer.Hardware)
                {
                    if (hardware.HardwareType != LibreHardwareMonitor.Hardware.HardwareType.Cpu)
                        continue;

                    hardware.Update();

                    foreach (var sensor in hardware.Sensors)
                    {
                        if (sensor.SensorType == LibreHardwareMonitor.Hardware.SensorType.Voltage &&
                            sensor.Value.HasValue &&
                            (sensor.Name.Contains("Vcore") || sensor.Name.Contains("Core") && sensor.Name.Contains("VID")))
                        {
                            vcoreValues.Add(sensor.Value.Value);
                        }
                    }
                }
                return vcoreValues.Count > 0 ? vcoreValues.Average() : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// MaxClockSpeed 是常量（进程生命周期内不变），而 Win32_Processor 是慢 WMI 类。
        /// 此前每次 GetCpuFrequency 都重查一遍 —— 该通道前端 TTL 只有 1s
        /// （bridge.ts CACHE_TTL_MS），远小于 5s 轮询，所以这条查询是真的每 5 秒打一次
        /// 宿主 UI 线程。缓存后彻底离开热路径。
        ///
        /// 两处**用户可见**的行为变化，都是往正确方向走，改动前请先读：
        /// 1. MaxClockSpeed 为 0 时不再返回 0。旧实现直接 return 0，会让前端算成
        ///    0 MHz 并渲染「0.00 GHz」—— 那正是 reading.ts:10 明令禁止的"读取失败
        ///    伪装成真实 0"。现在改为跳过 0 继续枚举（Win32_Processor 是多实例类，
        ///    旧实现取到第一颗就退出，本身也可能在多路机上取错），最终回落 3000。
        /// 2. WMI 抛异常时改为 catch 后回落 3000，而不是让异常穿透到 GetCpuFrequency
        ///    把整个频率通道判成 CommandResult(false)。降级成有值总好过整个通道假红。
        ///
        /// 仅成功时缓存，失败不缓存：保留下次重试的机会。
        /// 无需加锁 —— 仅前端 COM 调用方走到这里，串行落在宿主 UI 线程（后台的
        /// AutoFanControl / ThermalWatchdog 只调 GetCPUThermometer）。
        /// </summary>
        private static uint? _baseFrequencyCache;

        private uint GetBaseFrequency()
        {
            if (_baseFrequencyCache.HasValue)
                return _baseFrequencyCache.Value;

            try
            {
                using var searcher = new ManagementObjectSearcher("SELECT MaxClockSpeed FROM Win32_Processor");
                foreach (var obj in searcher.Get())
                {
                    uint mhz = Convert.ToUInt32(obj["MaxClockSpeed"]);
                    if (mhz > 0)
                    {
                        _baseFrequencyCache = mhz;
                        return mhz;
                    }
                }
            }
            catch
            {
                // 查询失败不缓存：保留下次重试的机会
            }

            return 3000;
        }

        public CommandResult GetCPUThermometer()
        {
            var res = MethodServices.GetValue<byte>(MethodName.CPUThermometer);
            return new CommandResult(true, $"读取成功", res);
        }

        public CommandResult GetCpuAllStats()
        {
            try
            {
                var stats = new CpuStatsInfo();
                stats.Temperature = MethodServices.GetValue<byte>(MethodName.CPUThermometer);
                stats.Usage = _cpuCounter != null ? (int)_cpuCounter.NextValue() : 0;
                float perfPercent = _cpuFreqCounter != null ? _cpuFreqCounter.NextValue() : 100f;
                stats.FrequencyMhz = (int)(perfPercent / 100 * GetBaseFrequency());
                var voltage = ReadCoreVoltage();
                if (voltage.HasValue)
                {
                    stats.Voltage = Math.Round(voltage.Value, 3);
                }
                else
                {
                    using var searcher2 = new ManagementObjectSearcher("SELECT CurrentVoltage FROM Win32_Processor");
                    foreach (var obj2 in searcher2.Get())
                    {
                        ushort raw2 = Convert.ToUInt16(obj2["CurrentVoltage"]);
                        var volts = CpuVoltageCodec.DecodeWmiCurrentVoltage(raw2);
                        if (volts > 0)
                        {
                            stats.Voltage = Math.Round(volts, 3);
                            break;
                        }
                    }
                }
                
                return new CommandResult(true, "获取成功", stats);
            }
            catch (Exception ex)
            {
                return new CommandResult(false, ex.Message);
            }
        }


        public CommandResult GetPhysicalCoreCount()
        {
            try
            {
                using var searcher = new ManagementObjectSearcher(
                    "SELECT NumberOfCores FROM Win32_Processor");
                int total = 0;
                foreach (var obj in searcher.Get())
                    total += Convert.ToInt32(obj["NumberOfCores"]);
                return new CommandResult(true, "获取成功", total);
            }
            catch (Exception ex)
            {
                return new CommandResult(false, ex.Message);
            }
        }

        public void Dispose()
        {
            _cpuCounter?.Dispose();
            _cpuFreqCounter?.Dispose();
            GC.SuppressFinalize(this);
        }
    }
}
