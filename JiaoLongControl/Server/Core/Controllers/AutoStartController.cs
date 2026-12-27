using System.Runtime.InteropServices;
using System.Security.Principal;
using JiaoLongControl.Server.Core.Utils;
using Microsoft.Win32.TaskScheduler;

namespace JiaoLongControl.Server.Core.Controllers;

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public class AutoStartController
{
    private const string AppName = "LongCore";
    private const string Description = "LongCore AutoStart";
    private const string BootArgument = "--boot";
    private static readonly log4net.ILog Logger = log4net.LogManager.GetLogger(typeof(AutoStartController));

    public CommandResult Enable()
    {
        using var ts = new TaskService();
        var td = ts.NewTask();
        td.RegistrationInfo.Description = Description;
        td.Triggers.Add(new LogonTrigger());

        string exePath = Environment.ProcessPath!;

        td.Actions.Add(new ExecAction(exePath, BootArgument, null));
        td.Principal.RunLevel = TaskRunLevel.Highest;
        td.Settings.MultipleInstances = TaskInstancesPolicy.IgnoreNew;
        // TaskScheduler 库默认电池模式下禁止启动/切电池时停止, 显式关闭以支持笔记本电池场景
        td.Settings.DisallowStartIfOnBatteries = false;
        td.Settings.StopIfGoingOnBatteries = false;
        ts.RootFolder.RegisterTaskDefinition(
            AppName,
            td,
            TaskCreation.CreateOrUpdate,
            null,
            null,
            TaskLogonType.InteractiveToken
        );
        return new CommandResult(true, "已启用开机自启");
    }

    /// <summary>只迁移本用户、当前安装路径的旧版默认任务。保留自定义延时和其他任务设置。</summary>
    internal static void UpgradeLegacyDelay()
    {
        try
        {
            using var ts = new TaskService();
            using var task = ts.GetTask(AppName);
            if (task is not { Enabled: true })
                return;

            var td = task.Definition;
            if (!TryRemoveLegacyDelay(td, Environment.ProcessPath!))
                return;

            // 只更新，不能把用户刚刚关闭的开机自启重新创建出来。
            ts.RootFolder.RegisterTaskDefinition(AppName, td, TaskCreation.Update,
                td.Principal.UserId, null, td.Principal.LogonType);
            Logger.Info("已取消旧版开机任务的 10 秒延迟，下次登录生效");
        }
        catch (Exception ex)
        {
            Logger.Warn($"更新开机任务延迟失败，保留原设置: {ex.Message}");
        }
    }

    internal static bool TryRemoveLegacyDelay(TaskDefinition td, string exePath)
    {
        if (td.RegistrationInfo.Description != Description ||
            td.Principal.LogonType != TaskLogonType.InteractiveToken ||
            td.Principal.RunLevel != TaskRunLevel.Highest ||
            td.Actions.Count != 1 || td.Actions[0] is not ExecAction action ||
            !string.Equals(action.Path, exePath, StringComparison.OrdinalIgnoreCase) ||
            action.Arguments != BootArgument || !string.IsNullOrEmpty(action.WorkingDirectory) ||
            td.Triggers.Count != 1 || td.Triggers[0] is not LogonTrigger { Enabled: true } logon ||
            !string.IsNullOrEmpty(logon.UserId) || logon.Delay != TimeSpan.FromSeconds(10))
            return false;

        using var user = WindowsIdentity.GetCurrent();
        var owner = td.Principal.UserId;
        if (string.IsNullOrEmpty(owner) || user.User == null ||
            (owner != user.User.Value && !user.User.Equals(new NTAccount(owner).Translate(typeof(SecurityIdentifier)))))
            return false;

        logon.Delay = TimeSpan.Zero;
        return true;
    }

    public CommandResult Disable()
    {
        using var ts = new TaskService();
        ts.RootFolder.DeleteTask(AppName, false);
        return new CommandResult(true, "已禁用开机自启");
    }

    public CommandResult IsEnabled()
    {
        using var ts = new TaskService();
        using var task = ts.GetTask(AppName);
        var enabled = task?.Enabled == true;
        return new CommandResult(true, enabled ? "开机自启已启用" : "开机自启未启用", enabled);
    }
}
