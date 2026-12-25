using System.IO;
using System.Text.Json;
using JiaoLongControl.Server.Core.Utils;
using log4net;

namespace JiaoLongControl.Server.Core.Services;

/// <summary>
/// EC 直写安全护栏：进程硬崩溃(断电/强杀/未捕获异常终止)后，
/// EC 可能停留在手动风扇模式(0xB20 掩码位被置位、转速被钉死)。
/// 运行期间通过心跳文件留下"手动模式存活"证据；
/// 下次启动时若心跳已过期且证据存在 → 立即恢复 EC 风扇自动模式。
/// 干净退出由 App.Cleanup() 的 RemoveFanSpeed 负责恢复并清除证据文件。
/// </summary>
public static class EcGuard
{
    private class GuardState
    {
        public bool Manual { get; set; }
        public DateTime HeartbeatUtc { get; set; }
        public int Pid { get; set; }
    }

    private static readonly ILog Logger = LogManager.GetLogger(typeof(EcGuard));
    private static readonly object Lock = new();
    private static Timer? _heartbeatTimer;
    private static bool _engaged;
    private static bool _exiting;

    /// <summary>是否仍处于手动风扇接管状态(退出时据此决定是否写 EC 恢复)。</summary>
    public static bool IsEngaged
    {
        get
        {
            lock (Lock)
                return _engaged;
        }
    }

    /// <summary>心跳写入周期。</summary>
    private const int HeartbeatIntervalMs = 5000;

    /// <summary>心跳超过该时长视为上一个进程已死亡(允许丢 3 拍)。</summary>
    private static readonly TimeSpan StaleThreshold = TimeSpan.FromSeconds(20);

    private static string StatePath =>
        Path.Combine(ConfigSerializer.ConfigDir, "ec_guard.json");

    /// <summary>手动风扇模式已接管 EC(置位 0xB20 掩码)时调用。幂等。</summary>
    public static void NoteEngaged()
    {
        lock (Lock)
        {
            if (_exiting)
                return;
            // 已接管时直接返回: 心跳由 5 秒定时器负责。旧实现在这里也写一次文件,
            // 于是控制环每写一次风扇转速就多一次磁盘写(两路风扇 = 每秒最多 2 次)。
            if (_engaged)
                return;

            _engaged = true;
            WriteStateFile();
            _heartbeatTimer ??= new Timer(
                _ => TouchStateFile(),
                null,
                HeartbeatIntervalMs,
                HeartbeatIntervalMs);
            Logger.Info("EC 护栏: 手动风扇模式已接管, 心跳护栏启动");
        }
    }

    /// <summary>已恢复 EC 自动模式(0xB20 清零)时调用。幂等。</summary>
    public static void NoteReleased()
    {
        lock (Lock)
        {
            _engaged = false;
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = null;
            TryDeleteStateFile();
            if (Logger.IsInfoEnabled && !_exiting)
                Logger.Info("EC 护栏: 已恢复自动模式, 心跳护栏解除");
        }
    }

    /// <summary>进程退出路径: 停心跳, 之后的恢复交给 Cleanup()。</summary>
    public static void MarkProcessExiting()
    {
        lock (Lock)
        {
            _exiting = true;
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = null;
        }
    }

    /// <summary>
    /// 启动恢复: 若上次运行崩溃时手动模式仍接管 EC(心跳过期),
    /// 立即恢复风扇自动模式。应在驱动就绪后尽早调用。
    /// </summary>
    public static void RecoverIfNeeded()
    {
        GuardState? state;
        lock (Lock)
        {
            state = ReadStateFile();
        }

        if (state is not { Manual: true })
        {
            TryDeleteStateFile();
            return;
        }

        var age = DateTime.UtcNow - state.HeartbeatUtc;

        // 本进程自己刚写过心跳: 不动 EC。
        if (state.Pid == Environment.ProcessId && age >= TimeSpan.Zero && age < StaleThreshold)
            return;

        // 只看时间会把"崩溃后 20 秒内重启"误判成活跃实例, 手动模式于是继续留在 EC 里没人管;
        // 系统时钟回拨(age 为负)同理。必须确认那个 Pid 真的还在跑。
        if (age < StaleThreshold && IsProcessAlive(state.Pid))
        {
            Logger.Info($"EC 护栏: 检测到活跃心跳(Pid={state.Pid}, {age.TotalSeconds:F0}s), 跳过恢复");
            return;
        }

        Logger.Warn($"EC 护栏: 上次运行疑似崩溃退出(心跳过期 {age.TotalSeconds:F0}s, Pid={state.Pid}), 恢复风扇自动模式");
        try
        {
            var fan = Interop.Bridge.Instance.Fan;
            if (fan.IsInitialized)
            {
                // 交还失败时**必须留着证据文件**: Blding64 交还失败不会调用 NoteReleased(),
                // 下面再无条件删一次就等于把"下次启动再救一次"的机会抹掉,
                // 手动掩码会永远留在 EC 里没人管。
                var handed = fan.RemoveFanSpeedPreservingAutoApply();
                if (!handed.Success)
                {
                    Logger.Error($"EC 护栏: 交还 EC 失败({handed.Message}), 保留证据文件, 下次启动重试");
                    return;
                }
                Logger.Warn("EC 护栏: 风扇自动模式已恢复");
            }
            else
            {
                Logger.Error("EC 护栏: 驱动未初始化, 无法恢复(将在下次启动重试)");
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("EC 护栏: 恢复失败: " + ex.Message, ex);
            return;
        }

        lock (Lock)
        {
            TryDeleteStateFile();
        }
    }

    /// <summary>心跳里记的进程是否还在跑。查不到(不存在或无权限)一律按已死处理, 宁可多恢复一次。</summary>
    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
            return false;

        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void TouchStateFile()
    {
        lock (Lock)
        {
            if (_engaged)
                WriteStateFile();
        }
    }

    private static void WriteStateFile()
    {
        try
        {
            Directory.CreateDirectory(ConfigSerializer.ConfigDir);
            var state = new GuardState
            {
                Manual = true,
                HeartbeatUtc = DateTime.UtcNow,
                Pid = Environment.ProcessId,
            };
            File.WriteAllText(StatePath, JsonSerializer.Serialize(state));
        }
        catch (Exception ex)
        {
            Logger.Warn("EC 护栏: 心跳写入失败: " + ex.Message);
        }
    }

    private static GuardState? ReadStateFile()
    {
        try
        {
            if (!File.Exists(StatePath))
                return null;
            return JsonSerializer.Deserialize<GuardState>(File.ReadAllText(StatePath));
        }
        catch (Exception ex)
        {
            Logger.Warn("EC 护栏: 心跳读取失败: " + ex.Message);
            return null;
        }
    }

    private static void TryDeleteStateFile()
    {
        try
        {
            if (File.Exists(StatePath))
                File.Delete(StatePath);
        }
        catch (Exception ex)
        {
            Logger.Warn("EC 护栏: 证据文件清理失败: " + ex.Message);
        }
    }
}
