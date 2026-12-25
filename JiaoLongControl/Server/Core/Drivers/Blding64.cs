using System.IO;
using System.Runtime.InteropServices;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Native;
using JiaoLongControl.Server.Core.Utils;
using log4net;

namespace JiaoLongControl.Server.Core.Drivers;

public class Blding64 : IDisposable
{
    private const string DllName = "JiaoLongDriver64.dll";
    private const string SysName = "JiaoLongDriver64.sys";
    private const string ServiceName = "JiaoLongDriver64";
    private readonly object _ioLock = new();
    private IntPtr _dllHandle = IntPtr.Zero;
    public bool IsInitialized { get; set; }

    [DllImport(DllName, EntryPoint = "InitializeBldring", CallingConvention = CallingConvention.StdCall)]
    private static extern bool InitializeBldring();

    [DllImport(DllName, EntryPoint = "ShutdownBldring", CallingConvention = CallingConvention.StdCall)]
    private static extern void ShutdownBldring();

    [DllImport(DllName, EntryPoint = "GetBLDPortVal", CallingConvention = CallingConvention.StdCall)]
    private static extern bool GetBLDPortVal(ushort wPortAddr, ref byte pdwPortVal, byte bSize);

    [DllImport(DllName, EntryPoint = "SetBLDPortVal", CallingConvention = CallingConvention.StdCall)]
    private static extern bool SetBLDPortVal(ushort wPortAddr, byte dwPortVal, byte bSize);

    private bool ReadPort(ushort portAddr, out byte value)
    {
        value = 0;
        return GetBLDPortVal(portAddr, ref value, 1);
    }

    private bool WritePort(ushort portAddr, byte value)
    {
        return SetBLDPortVal(portAddr, value, 1);
    }

    // ── EC 直写安全护栏 ─────────────────────────────────────────────
    // 允许写入的 EC 地址白名单(读操作不限制)。任何白名单外的写入直接拒绝:
    // EC 覆盖键盘灯/电源策略等关键寄存器, 写错地址可能导致硬件异常。
    private static readonly HashSet<ushort> WritableAddresses = new()
    {
        ECMemoryTable.Fan1_RPM_SET, // 0xC83C CPU 风扇转速
        ECMemoryTable.Fan2_RPM_SET, // 0xC83D GPU 风扇转速
        0xB20,                      // 风扇手动/自动模式掩码
        0x1060,                     // EC_init 索引协议使能位
    };

    // 同地址同值的重复写入在窗口内直接跳过(节流), 避免控制环高频重写 EC
    private const int ThrottleWindowMs = 300;
    private readonly Dictionary<ushort, (byte Value, DateTime At)> _lastWrites = new();

    private bool ThrottledWrite(ushort address, byte data)
    {
        if (!WritableAddresses.Contains(address))
        {
            log4net.LogManager.GetLogger(typeof(Blding64))
                .Error($"EC 护栏: 拒绝白名单外写入 0x{address:X4}={data:X2}");
            return false;
        }

        lock (_lastWrites)
        {
            if (_lastWrites.TryGetValue(address, out var last) &&
                last.Value == data &&
                (DateTime.UtcNow - last.At).TotalMilliseconds < ThrottleWindowMs)
            {
                return true; // 已是目标值, 视为成功
            }
        }

        // 只有底层写成功才记入节流缓存, 避免失败写入被后续调用误判为已完成
        if (!EC_RAM_WRITE(address, data))
            return false;

        lock (_lastWrites)
        {
            _lastWrites[address] = (data, DateTime.UtcNow);
        }
        return true;
    }

    public Blding64()
    {
        try
        {
            string driverFolderPath = Path.Combine(AppContext.BaseDirectory, "Drivers", "Blding");
            string fullDllPath = Path.Combine(driverFolderPath, DllName);
            string fullSysPath = Path.Combine(driverFolderPath, SysName);
            if (!File.Exists(fullSysPath))
                throw new FileNotFoundException($"Driver file not found: {fullSysPath}");

            _dllHandle = Kernel32.LoadLibrary(fullDllPath);
            if (_dllHandle == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                throw new Exception($"Failed to load DLL ({DllName}), ErrorCode: {err}");
            }

            DriverLoader.LoadDriver(ServiceName, fullSysPath);
            IsInitialized = InitializeBldring();
            if (!IsInitialized)
                throw new Exception("DLL initialization failed");
            EC_init();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>实测机型的 EC 芯片 ID(MRID6 板型)。不匹配时风扇寄存器布局未知, 拒绝写入。</summary>
    private const byte ExpectedEcChipId = 0x55;

    private bool _ecChipVerified;
    private byte _ecChipId;

    private void EC_init()
    {
        if (!EC_RAM_READ(0x2000, out byte EC_CHIP_ID1))
            return;

        if (EC_CHIP_ID1 == ExpectedEcChipId)
        {
            if (!EC_RAM_READ(0x1060, out byte val))
                return;
            EC_RAM_WRITE(0x1060, (byte)(val | 0x80));
        }
    }

    /// <summary>
    /// 风扇寄存器可写性前置: EC 芯片 ID 必须与实测机型一致。
    /// 读不到芯片 ID 时本拍拒绝(不猜), 下一次写入再验一次; 读到但不匹配则永久拒绝。
    /// 刻意不抛异常 —— 无匹配 EC 的机器仍应能正常使用 WMI 侧功能, 不能因为风扇不可写就整机起不来。
    /// </summary>
    private bool EnsureEcWritable()
    {
        if (_ecChipVerified)
            return _ecChipId == ExpectedEcChipId;

        if (!EC_RAM_READ(0x2000, out var id))
            return false;

        _ecChipId = id;
        _ecChipVerified = true;
        if (id != ExpectedEcChipId)
        {
            LogManager.GetLogger(typeof(Blding64))
                .Error($"EC 护栏: 芯片 ID 0x{id:X2} 与实测机型 0x{ExpectedEcChipId:X2} 不符, 拒绝一切风扇写入");
        }

        return _ecChipId == ExpectedEcChipId;
    }

    /// <summary>
    /// EC 风扇转速寄存器单位 100 RPM。
    /// 上限取 58 (=5800 RPM): 官方客户端 fastestMode_FanSpeed_MaxValue = 58 且默认曲线最高点亦为 5800
    /// (decompiled/main.cs:738); 68 可能只是寄存器可写范围, 并非厂商允许转速, 故不采用。
    /// 超出该值的写入在 EC 侧行为未定义, 一律拒绝。
    /// </summary>
    private const byte FanSpeedRawMax = 58;

    /// <summary>低于该值(1500 RPM)时记录告警: 手动模式下过低的转速叠加高负载有散热风险。</summary>
    private const byte FanSpeedLowWarn = 15;

    /// <summary>
    /// 转速合法性校验。这是全项目唯一"软件可造成物理损伤"的通路 ——
    /// 手动模式(0xB20 置位)下转速被钉死会绕开 EC 自身的温控风扇曲线,
    /// 转速 0 即意味着满载时散热彻底失效。因此 0 必须硬性拒绝。
    /// </summary>
    private static bool ValidateFanSpeed(byte speed, string which)
    {
        if (speed == 0)
        {
            LogManager.GetLogger(typeof(Blding64))
                .Error($"EC 护栏: 拒绝将{which}风扇设为 0 —— 手动模式下风扇停转会导致散热失效, 该写入已拦截");
            return false;
        }

        if (speed > FanSpeedRawMax)
        {
            LogManager.GetLogger(typeof(Blding64))
                .Warn($"EC 护栏: 拒绝{which}风扇转速 {speed}(={speed * 100} RPM), 超出 EC 规格上限 {FanSpeedRawMax}(={FanSpeedRawMax * 100} RPM)");
            return false;
        }

        if (speed < FanSpeedLowWarn)
        {
            LogManager.GetLogger(typeof(Blding64))
                .Warn($"EC 护栏: {which}风扇转速 {speed}(={speed * 100} RPM) 偏低, 手动模式下高负载有散热风险");
        }

        return true;
    }

    /// <summary>0xB20 里属于风扇的两位: 0x02 CPU / 0x08 GPU。</summary>
    private const byte FanManualMaskBits = 0x02 | 0x08;

    public bool CpuFanSetSpeed(byte speed)
    {
        if (!ValidateFanSpeed(speed, "CPU") || !EnsureEcWritable())
            return false;

        // 写转速与置掩码必须都成功才算接管成功。旧实现丢弃两者返回值恒返回 true,
        // 于是"掩码已置、转速没写"(EC 自动被绕开而转速停在旧值)与反向的半状态都会被
        // 上层当成已应用 —— 看门狗与控制循环的成败判定因此全部失真。
        if (!ThrottledWrite(ECMemoryTable.Fan1_RPM_SET, speed))
            return false;
        if (!SetManualMask(0x02))
            return false;

        Core.Services.EcGuard.NoteEngaged();
        return true;
    }

    public bool GpuFanSetSpeed(byte speed)
    {
        if (!ValidateFanSpeed(speed, "GPU") || !EnsureEcWritable())
            return false;

        if (!ThrottledWrite(ECMemoryTable.Fan2_RPM_SET, speed))
            return false;
        if (!SetManualMask(0x08))
            return false;

        Core.Services.EcGuard.NoteEngaged();
        return true;
    }

    /// <summary>
    /// 0xB20 读改写整段持锁, 防止双风扇路径并发丢位; 位已置则跳过写。
    /// 读失败时**绝不写**: EC_RAM_READ 失败会返回 0, 拿它做读改写会把其它位一并清掉。
    /// </summary>
    private bool SetManualMask(byte bit)
    {
        lock (_ioLock)
        {
            if (!EC_RAM_READ(0xB20, out byte mask))
                return false;
            if ((mask & bit) != 0)
                return true;
            return EC_RAM_WRITE(0xB20, (byte)(mask | bit));
        }
    }

    /// <summary>
    /// 交还 EC 自动温控。**先清掩码并读回确认, 再把转速寄存器清 0** ——
    /// 顺序反过来会留下"掩码仍置位 + 转速 0"的窗口, 那是 ValidateFanSpeed 注释里
    /// 全项目唯一可造成物理损伤的形态, 而这个窗口在每次交还时都会出现。
    /// 只清风扇两位, 不整字节写 0, 免得误清其它子系统的位。
    /// 任何一步失败都返回 false 且**不调用 NoteReleased** —— 证据文件必须留着,
    /// 下次启动才有机会再救一次。
    /// </summary>
    public bool RemoveFanSpeed()
    {
        lock (_ioLock)
        {
            if (!EC_RAM_READ(0xB20, out byte mask))
                return false;

            if ((mask & FanManualMaskBits) != 0)
            {
                if (!EC_RAM_WRITE(0xB20, (byte)(mask & ~FanManualMaskBits)))
                    return false;
                if (!EC_RAM_READ(0xB20, out byte verify) || (verify & FanManualMaskBits) != 0)
                    return false;
            }

            if (!EC_RAM_WRITE(ECMemoryTable.Fan1_RPM_SET, 0))
                return false;
            if (!EC_RAM_WRITE(ECMemoryTable.Fan2_RPM_SET, 0))
                return false;
        }

        Core.Services.EcGuard.NoteReleased();
        return true;
    }

    private bool EC_RAM_WRITE(ushort iIndex, byte data)
    {
        lock (_ioLock)
        {
            byte highByte = (byte)(iIndex >> 8);
            byte lowByte = (byte)(iIndex & 0xFF);

            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2E)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, 0x11)) return false;
            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2F)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, highByte)) return false;

            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2E)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, 0x10)) return false;
            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2F)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, lowByte)) return false;

            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2E)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, 0x12)) return false;
            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2F)) return false;

            return WritePort(ECMemoryTable.EC_DATA_PORT, data);
        }
    }

    /// <summary>
    /// 读 EC 寄存器。任何一步端口操作失败都返回 false —— 旧实现忽略全部返回值,
    /// 失败时把 0 当成读到的值交给调用方, 读改写因此会静默清掉无关位。
    /// </summary>
    private bool EC_RAM_READ(ushort iIndex, out byte data)
    {
        data = 0;
        lock (_ioLock)
        {
            byte highByte = (byte)(iIndex >> 8);
            byte lowByte = (byte)(iIndex & 0xFF);

            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2E)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, 0x11)) return false;
            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2F)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, highByte)) return false;

            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2E)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, 0x10)) return false;
            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2F)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, lowByte)) return false;

            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2E)) return false;
            if (!WritePort(ECMemoryTable.EC_DATA_PORT, 0x12)) return false;
            if (!WritePort(ECMemoryTable.EC_ADDR_PORT, 0x2F)) return false;

            return ReadPort(ECMemoryTable.EC_DATA_PORT, out data);
        }
    }

    public void Dispose()
    {
        if (IsInitialized)
        {
            try
            {
                ShutdownBldring();
            }
            catch
            {
            }

            IsInitialized = false;
        }

        if (_dllHandle != IntPtr.Zero)
        {
            Kernel32.FreeLibrary(_dllHandle);
            _dllHandle = IntPtr.Zero;
        }

        try
        {
            DriverLoader.UnloadDriver(ServiceName);
        }
        catch
        {
        }

        GC.SuppressFinalize(this);
    }

    ~Blding64() => Dispose();
}