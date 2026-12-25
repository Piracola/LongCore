using System.Runtime.InteropServices;
using JiaoLongControl.Server.Core.Controllers;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Utils;
using Microsoft.Web.WebView2.Core;

namespace JiaoLongControl.Server.Interop
{
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.AutoDual)]
    public class Bridge : IDisposable
    {
        private static readonly log4net.ILog Logger =
            log4net.LogManager.GetLogger(typeof(Bridge));

        private static readonly System.Lazy<Bridge> _instance = new(() => new());

        /// <summary>
        /// 全局单例。**首次访问会构造全部控制器并加载 EC 驱动、写 EC 0x1060** ——
        /// 退出路径必须先问 <see cref="IsCreated"/>, 不能为了"清理"去碰它:
        /// --quit 与第二实例原本就是这样意外加载并删除了与官方控制中心共用的驱动服务。
        /// </summary>
        public static Bridge Instance => _instance.Value;

        /// <summary>实例是否已被构造。退出清理据此决定要不要碰驱动。</summary>
        public static bool IsCreated => _instance.IsValueCreated;

        internal static void DisposeIfCreated()
        {
            if (_instance.IsValueCreated)
                _instance.Value.Dispose();
        }

        private bool _disposed;

        private CoreWebView2? _webView;
        private const int SaveIntervalMs = 5000;

        private readonly object _configLock = new();
        private Timer _saveTimer;
        internal JiaoLongConfig Config { get; private set; } = null!;

        public Bridge()
        {
            Config = ConfigSerializer.Load();
            // 日志策略在配置就绪后立即生效。放在 Bridge 构造函数里而不是 App.OnStartup:
            // ConfigSerializer.Load() 本身就会写日志(越界收敛等), 尽早应用才能覆盖它。
            LogRuntime.Apply(Config.Log);
            _saveTimer = new Timer(
                _ => FlushIfDirty(),
                null,
                SaveIntervalMs,
                SaveIntervalMs);
        }
        
        public void ApplyConfig(JiaoLongConfig config)
        {
            // 空配置直接拒绝: 否则 Config 会被置 null, 之后每个读配置的地方都要防一次,
            // 而 AutoFanControl 每秒都在读(Fan 节的封顶字段就在那条路径上)。
            if (config is null)
                return;

            lock (_configLock)
            {
                // 噪音封顶的字段只由 AutoFanControl 的封顶接口写, 前端那份 config 是它拉取时的
                // 快照。若前端在开关封顶之后又保存了别的设置(曲线 / 日志级别), 整份覆盖会把
                // 这些字段推回旧值 —— 结果是"配置说没封顶、硬件还在封顶", 下次启动 SelfStart
                // 还会按错误的那份恢复。以硬件侧为准, 让无关保存碰不到它们。
                if (Config?.Fan != null && config.Fan != null)
                {
                    config.Fan.CeilingEnabled = Config.Fan.CeilingEnabled;
                    config.Fan.RpmCap = Config.Fan.RpmCap;
                    config.Fan.CeilingTempWallC = Config.Fan.CeilingTempWallC;
                    config.Fan.CeilingAutoApplyOnBoot = Config.Fan.CeilingAutoApplyOnBoot;
                    // 封顶开着时 Fan.Enabled 必须是 true —— 上限要有执行者。前端那份快照若在
                    // 开关封顶之后 500ms 内刚好有一次曲线自动保存, 会把 Enabled 推回旧值,
                    // 这里按 UpdateFanCeiling 的同口径强制一次, 别指望下次开机才纠正。
                    if (config.Fan.CeilingEnabled)
                        config.Fan.Enabled = true;
                }
                Config = config;
            }

            // 设置页保存后即时生效, 无需重启(改日志级别却要重启是很糟的体验)。
            LogRuntime.Apply(config?.Log);

            try
            {
                _webView?.PostWebMessageAsJson("{\"type\":\"config-changed\"}");
            }
            catch (Exception ex)
            {
                Logger.Warn($"config-changed 通知失败: {ex.Message}");
            }
        }
        internal void FlushIfDirty()
        {
            try
            {
                string memoryYaml;
                lock (_configLock)
                {
                    memoryYaml = ConfigSerializer.Serialize(Config);
                }

                var diskYaml = ConfigSerializer.ReadFileContent();
                if (diskYaml != memoryYaml)
                {
                    lock (_configLock)
                    {
                        ConfigSerializer.Save(Config);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Warn($"配置差异落盘失败: {ex.Message}");
            }
        }

        public void InitWebView(CoreWebView2 webView)
        {
            _webView = webView;
        }

        /// <summary>
        /// 噪音封顶的配置写入。只给 AutoFanControl.SetNoiseCeiling 用 ——
        /// 硬件下发与配置意图必须一次写成: 只写一半的话, 下次启动 SelfStart 会把
        /// 一个并不存在的状态当成用户意图恢复("配置说封顶但温度墙没下发"就是灾难)。
        /// </summary>
        internal void UpdateFanCeiling(bool enabled, int? rpmCap = null, int? tempWallC = null)
        {
            lock (_configLock)
            {
                Config.Fan.CeilingEnabled = enabled;
                if (rpmCap is int cap) Config.Fan.RpmCap = Math.Clamp(cap, 1500, 5800);
                if (tempWallC is int wall) Config.Fan.CeilingTempWallC = Math.Clamp(wall, 60, 100);
                // 上限靠曲线服务执行; 顺带把"软件接管风扇"落成 true, 否则下次启动
                // SelfStart 不会拉起曲线服务, 上限就没人执行。
                if (enabled) Config.Fan.Enabled = true;
                ConfigSerializer.Save(Config);
            }
        }

        /// <summary>
        /// 保存噪音封顶的参数与“启动时自动应用”意愿。只改配置，不碰硬件；真正启用仍由
        /// AutoFanControl.SetNoiseCeiling 按先温度墙、后转速上限的顺序执行。
        /// </summary>
        internal void UpdateFanCeilingProfile(int rpmCap, int tempWallC, bool autoApplyOnBoot)
        {
            lock (_configLock)
            {
                Config.Fan.RpmCap = Math.Clamp(rpmCap, 1500, 5800);
                Config.Fan.CeilingTempWallC = Math.Clamp(tempWallC, 60, 100);
                Config.Fan.CeilingAutoApplyOnBoot = autoApplyOnBoot;
                ConfigSerializer.Save(Config);
            }
        }

        public CpuController CPU { get; } = new();
        public FanController Fan { get; } = new();
        public GpuController GPU { get; } = new();
        public LogoLightController LogoLight { get; } = new();
        public PerformanceModeController PerformanceMode { get; } = new();
        public ConfigController ConfigCtrl { get; } = new();
        public AutoStartController AutoStart { get; } = new();
        public AutoFanControl AutoFan { get; } = new();
        public PowerController Power { get; } = new();
        public NvidiaGpuController NvidiaGpu { get; } = new();
        public RyzenSmuController RyzenSmu { get; } = new();
        public SystemInfoController SystemInfo { get; } = new();
        public HotkeyController Hotkey { get; } = new();

        /// <summary>向前端推送 WebView 消息(如 mode-changed)。浏览器直连/未就绪时静默跳过。</summary>
        internal void NotifyWeb(string json)
        {
            try
            {
                _webView?.PostWebMessageAsJson(json);
            }
            catch (Exception ex)
            {
                Logger.Warn($"Web 通知失败: {ex.Message}");
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            // 先停生产者(看门狗 + 控制循环), 确认没有新写入再释放驱动 —— 顺序反过来会让
            // 控制循环在 FreeLibrary 之后继续 P/Invoke 进已释放的 DLL。
            Core.Services.ThermalWatchdog.Stop();
            AutoFan.Dispose();

            _saveTimer?.Dispose();
            _saveTimer = null!;   // Dispose 后不再使用, 仅切断 Timer 引用
            FlushIfDirty();
            Hotkey.Dispose();
            CPU.Dispose();

            if (AutoFan.IsRunning().Data is true)
            {
                // 控制循环没能在 2 秒内停下: 保留驱动不卸载, 否则它下一拍写的就是已释放的 DLL。
                Logger.Error("控制循环未停止: 保留 EC 驱动不卸载, 避免写入已释放的 DLL");
            }
            else
            {
                Fan.Dispose();
            }

            RyzenSmu.Dispose();
            NvidiaGpu.Dispose();
        }
    }
}
