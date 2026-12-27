using System.Diagnostics;
using System.Reflection;
using Microsoft.Win32;
using System.Windows;
using JiaoLongControl.Server.Interop;
using JiaoLongControl.Server.Core.Controllers;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Utils;
using log4net;
using log4net.Config;

namespace JiaoLongControl.Server
{
    public partial class App : Application
    {
        private static Mutex? _mutex;
        private EventWaitHandle? _quitEvent;
        private MainWindow? _mainWindow;
        private volatile bool _startupOk;
        private readonly CancellationTokenSource _exiting = new();
        private Task _hotkeyStartup = Task.CompletedTask;
        private Task _resume = Task.CompletedTask;
        internal Task HardwareReady { get; private set; } = Task.CompletedTask;
        private readonly ILog Logger = LogManager.GetLogger(typeof(App));

        /// <summary>安装器用它请求正在运行的实例优雅退出(见 --quit 处理)。</summary>
        internal const string QuitEventName = "LongCore_Quit_Request";

        /// <summary>启动耗时计时。冷启动白屏排查用：各阶段打点见 App.OnStartup 与 MainWindow。</summary>
        internal static readonly Stopwatch StartupClock = new();

        /// <summary>应用版本（AssemblyMetadata AppVersion），版本变化时才清理 WebView2 磁盘缓存。</summary>
        internal static string Version { get; private set; } = "0.0.0";

        protected override async void OnStartup(StartupEventArgs e)
        {
            StartupClock.Start();
            XmlConfigurator.Configure();

            // 开机段诊断: 整个启动链里只有这一条能跨"内核启动"这条线。
            // 它记录从内核加载到本进程启动的间隔, 因此能把"Windows 自己起得慢"和"本程序起得慢"
            // 分开: 同一台机器上后续各阶段(配置/窗口/WebView)稳定在几秒, 若这一条数值明显变大,
            // 时间就花在登录之前, 与本程序的启动耗时无关。对照事件日志 Kernel-General 12 号事件
            // (内核启动时刻)即可得到逐次开机的可比值。
            bool bootArg = e.Args.Any(a => a.Equals("--boot", StringComparison.OrdinalIgnoreCase));
            Logger.Info($"启动计时: 进程启动 | 距内核启动 {Environment.TickCount64 / 1000.0:F1}s | " +
                        $"固件自检(上次) {ReadFirmwarePostTime()} | " +
                        $"启动方式={(bootArg ? "开机自启(--boot)" : "手动")} | 墙钟 {DateTime.Now:HH:mm:ss.fff}");

            // 安装器用: "LongCore.exe --quit" 只负责让正在运行的实例优雅退出
            // (走 EcGuard 恢复 + 驱动卸载, 而不是被强杀留下半挂起的驱动), 本进程随即结束。
            if (e.Args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase)))
            {
                RequestRunningInstanceExit();
                Current.Shutdown();
                return;
            }

            const string appName = "LongCore_Main_Instance";
            bool createdNew;
            _mutex = new Mutex(true, appName, out createdNew);
            if (!createdNew)
            {
                MessageBox.Show("程序已在运行中。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                Current.Shutdown();
                return;
            }

            StartQuitRequestWatcher();

            var version = "0.0.0";
            foreach (var attr in Assembly.GetExecutingAssembly()
                         .GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (attr.Key == "AppVersion")
                {
                    version = attr.Value ?? "0.0.0";
                    break;
                }
            }

            Version = version;
            // 全局异常兜底：任何未处理异常都记录日志，避免闪退后无迹可查
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                Logger.Fatal("AppDomain 未处理异常（应用即将终止）: " +
                             (args.ExceptionObject as Exception)?.ToString(), args.ExceptionObject as Exception);
                Cleanup();
            };

            // UI 线程（Dispatcher）未处理异常：记录日志并阻止闪退
            DispatcherUnhandledException += (_, e) =>
            {
                Logger.Error("UI 线程未处理异常: " + e.Exception, e.Exception);
                e.Handled = true;
            };

            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                Logger.Error("未观察到的 Task 异常: " + e.Exception, e.Exception);
                e.SetObserved();
            };

            AppDomain.CurrentDomain.ProcessExit += (_, __) => Cleanup();

            base.OnStartup(e);

            _ = StartupWatchdogAsync();
            try
            {
                var config = ConfigSerializer.Initialize(version);
                LogRuntime.Apply(config.Log);
                Logger.Info($"启动计时: 配置装载完成 {StartupClock.ElapsedMilliseconds}ms");
                var startInTray = bootArg && config.App.BootMinimized;

                // 窗口和 WebView2 与硬件并行初始化。EC 崩溃恢复、开机策略、开放写入依次完成。
                HardwareReady = Task.Run(() => InitializeHardware(config));
                _mainWindow = new MainWindow(this, config.App.Theme, startInTray);

                if (startInTray)
                    _ = _mainWindow.SchedulePrewarmAsync();
                else
                {
                    _mainWindow.Show();
                    Logger.Info($"启动计时: 主窗口已显示 {StartupClock.ElapsedMilliseconds}ms");
                }

                await HardwareReady;
                _startupOk = true;
                if (!_exiting.IsCancellationRequested)
                    _ = RunMaintenanceAsync(_exiting.Token);
            }
            catch (Exception ex)
            {
                _startupOk = true; // 已明确失败，不再弹第二个超时提示
                Logger.Fatal("启动失败，进程退出", ex);
                if (_exiting.IsCancellationRequested)
                    return;
                _exiting.Cancel();
                try
                {
                    MessageBox.Show(
                        "LongCore 启动失败：\n" + ex.Message + "\n\n硬件驱动可能被上一次运行的进程占用，请重启电脑后重试。",
                        "LongCore",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
                finally
                {
                    if (_mainWindow != null)
                        _mainWindow.ExitFromOutside();
                    else
                    {
                        await StopStartupAsync();
                        Shutdown();
                    }
                }
            }
        }

        private void InitializeHardware(JiaoLongConfig config)
        {
            Bridge.Initialize(config);
            Core.Services.EcGuard.RecoverIfNeeded();
            if (_exiting.IsCancellationRequested)
                return;
            Core.Services.ThermalWatchdog.Start();
            Logger.Info($"启动计时: 硬件桥接与 EC 护栏就绪 {StartupClock.ElapsedMilliseconds}ms");

            // 恢复封顶中途切档可能关闭命令 23。等温度墙与风扇的事务完整收尾才接受按键和前端写入。
            RestorePolicies(isResume: false);
            Logger.Info($"启动计时: 开机策略执行结束 {StartupClock.ElapsedMilliseconds}ms");
            // WMI 订阅可能耗时数秒，不让界面等它。
            _hotkeyStartup = Task.Run(() =>
            {
                if (_exiting.IsCancellationRequested)
                    return;
                try
                {
                    Bridge.Instance.Hotkey.Start();
                }
                catch (Exception ex)
                {
                    Logger.Error("热键监听启动异常", ex);
                }
            });
        }

        private void RestorePolicies(bool isResume)
        {
            if (_exiting.IsCancellationRequested)
                return;
            try
            {
                _ = new SelfStart(isResume);
            }
            catch (Exception ex)
            {
                Logger.Error(isResume ? "唤醒后恢复策略异常" : "开机恢复策略异常", ex);
            }
        }

        internal void ResumePolicies()
        {
            // 在 Dispatcher 上串联唤醒、退出，避免两次恢复重叠，或卸载驱动时仍在写入。
            if (_exiting.IsCancellationRequested || !_resume.IsCompleted)
                return;
            _resume = Task.Run(async () =>
            {
                await HardwareReady;
                RestorePolicies(isResume: true);
            });
        }

        internal async Task StopStartupAsync()
        {
            _exiting.Cancel();
            // 初始化异常由 OnStartup 统一处理。先等它结束，再读取它创建的热键订阅任务。
            await HardwareReady.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await Task.WhenAll(_resume, _hotkeyStartup).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        private static async Task RunMaintenanceAsync(CancellationToken exiting)
        {
            try
            {
                // 计划任务维护和联网检查都不参与首屏或控制循环，避开登录时的磁盘和网络争用。
                await Task.Delay(TimeSpan.FromSeconds(5), exiting).ConfigureAwait(false);
                AutoStartController.UpgradeLegacyDelay();
                await Task.Delay(TimeSpan.FromSeconds(25), exiting);
                await new InnoUpdater(Version).CheckForUpdatesAsync();
            }
            catch (OperationCanceledException) when (exiting.IsCancellationRequested)
            {
            }
        }

        /// <summary>
        /// 读 Windows 自己记下的固件自检耗时(bootmgr 每次开机写入那个键, 单位毫秒) ——
        /// 任务管理器「启动应用」页那个"上次 BIOS 时间"就是它, 也正是"按下电源到出现转圈"
        /// 那一段唯一可留证的数值。本程序在那一刻根本还没被加载, 所以排查"开机变慢"时
        /// 先看这一项: 它在变而后面各阶段不变, 说明时间花在固件侧, 与我们的启动耗时无关。
        /// 读不到就返回"未知", 绝不因为一条诊断信息影响启动。
        /// </summary>
        private static string ReadFirmwarePostTime()
        {
            try
            {
                using var power = Registry.LocalMachine.OpenSubKey(
                    @"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
                if (power?.GetValue("FwPOSTTime") is int ms && ms > 0)
                    return $"{ms / 1000.0:F1}s";
            }
            catch
            {
            }

            return "未知";
        }

        /// <summary>
        /// 启动看门狗: Bridge/驱动初始化有可能【永久阻塞】(典型场景: 驱动被上一次运行的进程强杀后
        /// 留在半挂起状态, DeviceIoControl 永不返回)。那种情况下进程既没有窗口也没有托盘图标,
        /// 用户只会在再次启动时看到"程序已在运行中"。这里兜底给出可见提示并结束进程 ——
        /// 至少让问题可见, 并把互斥体放掉(否则安装器也停不掉这个实例)。
        /// </summary>
        private async Task StartupWatchdogAsync()
        {
            await Task.Delay(TimeSpan.FromSeconds(40)).ConfigureAwait(false);
            if (_startupOk)
                return;
            Logger.Error("启动超时: 40s 内窗口或硬件桥接未就绪");
            try
            {
                MessageBox.Show(
                    "LongCore 启动超时：硬件驱动可能仍被上一次运行的进程占用。\n\n请重启电脑后重试。",
                    "LongCore",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
                // UI 线程可能已阻塞, 弹窗失败也要退出
            }
            if (!_startupOk) // 用户阅读提示期间可能已完成初始化
                Environment.Exit(1);
        }

        /// <summary>监听外部退出请求(安装器 --quit), 派发到 UI 线程, 走与托盘「退出」相同的路径。</summary>
        private void StartQuitRequestWatcher()
        {
            try
            {
                _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
                var waiter = new Thread(() =>
                {
                    try
                    {
                        _quitEvent.WaitOne();
                    }
                    catch
                    {
                        return;
                    }
                    Logger.Info("收到外部退出请求(--quit), 优雅退出中");
                    try
                    {
                        Dispatcher.BeginInvoke(new Action(() => _mainWindow?.ExitFromOutside()));
                    }
                    catch
                    {
                        // 退出中 Dispatcher 可能已关闭
                    }
                })
                {
                    IsBackground = true,
                    Name = "QuitRequestWatcher"
                };
                waiter.Start();
            }
            catch (Exception ex)
            {
                Logger.Warn("退出请求监听启动失败: " + ex.Message);
            }
        }

        /// <summary>--quit 模式: 给正在运行的实例发退出信号(没在运行则什么也不做)。</summary>
        private void RequestRunningInstanceExit()
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(QuitEventName, out var evt))
                {
                    using (evt)
                        evt.Set();
                    Logger.Info("--quit: 已请求正在运行的实例退出");
                }
                else
                {
                    Logger.Info("--quit: 没有正在运行的实例");
                }
            }
            catch (Exception ex)
            {
                Logger.Warn("--quit 请求失败: " + ex.Message);
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Cleanup();
            base.OnExit(e);
        }

        private void Cleanup()
        {
            try
            {
                _exiting.Cancel();
                Core.Services.EcGuard.MarkProcessExiting();
                Core.Services.ThermalWatchdog.Stop();

                // --quit、第二实例和初始化失败路径没有驱动需要释放。
                if (!Bridge.IsCreated)
                    return;

                // 先停控制循环再交还 EC: 反过来控制循环下一拍会把手动掩码写回来。
                // 停不下来就不交还: 交还了也会被下一拍把掩码写回去, 白写一次 EC。
                // 证据文件留着, 下次启动由 EcGuard 再救一次。
                var stopped = Bridge.Instance.AutoFan.Stop();
                if (!stopped.Success)
                    Logger.Error($"退出清理: 控制循环未停止({stopped.Message}), 跳过交还 EC 以免掩码被写回");
                // 仅在手动风扇仍接管 EC 时恢复自动模式, 避免每次退出都无谓写 EC
                else if (Core.Services.EcGuard.IsEngaged)
                    Bridge.Instance.Fan.RemoveFanSpeedPreservingAutoApply();
                Bridge.DisposeIfCreated();
            }
            catch (Exception ex)
            {
                Logger.Error("Cleanup failed: " + ex.Message, ex);
            }
        }
    }
}
