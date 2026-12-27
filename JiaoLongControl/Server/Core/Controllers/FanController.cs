using System.Runtime.InteropServices;
using JiaoLongControl.Server.Core.Drivers;
using JiaoLongControl.Server.Core.Models;
using JiaoLongControl.Server.Core.Services;
using JiaoLongControl.Server.Core.Utils;

namespace JiaoLongControl.Server.Core.Controllers;

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.AutoDual)]
public class FanController : Blding64
{
    public CommandResult GetFanSpeed()
    {
        Tuple<int, int> CPUGPUFanSpeed = MethodServices.GetValue<Tuple<int, int>>(MethodName.CPUGPUFanSpeed);
        // WMI 读取失败时返回 (-1, -1)。真正的停转读数 0 仍然有效。
        if (CPUGPUFanSpeed.Item1 < 0 || CPUGPUFanSpeed.Item2 < 0)
            return new CommandResult(false, "未读到风扇转速");

        var fanSpeedInfo = new FanSpeedInfo
        {
            CPUFanSpeed = CPUGPUFanSpeed.Item2,
            GPUFanSpeed = CPUGPUFanSpeed.Item1
        };
        return new CommandResult(true, "获取成功", fanSpeedInfo);
    }

    public CommandResult SetFanSpeed(byte fanSpeed)
    {
        // 噪音封顶启用期间本方法不会把转速压到上限: 它没有 curve 上下文, 属于"调用者自己负责"
        // 的裸写口。过温看门狗已改为只降功耗、不写风扇, 因此本方法现在没有生产调用者;
        // 未来把它接回任何 UI 之前, 必须先过 AutoFanControl 的封顶, 否则就是一条绕过红线的路。
        // Data 可能为 null(读取失败), 此时按"未开启强冷"处理, 不触发复位
        if (GetMaxFanSpeedSwitch().Data is bool maxSwitchOn && maxSwitchOn)
        {
            // 此处为兼容性设置，为避免官方控制台冲突设计。
            // 该方法标了 [Obsolete]（官方控制台会与我们抢同一个强冷开关），
            // 但正是为了避让官方控制台才必须调用它。局部抑制而非整类禁用:
            // 整类禁用会让本文件将来新增的过时调用一起静默。
#pragma warning disable CS0618
            SetMaxFanSpeedSwitch(false);
#pragma warning restore CS0618
        }

        if (IsInitialized)
        {
            // 两路均可能被安全护栏拒绝(转速 0 / 超出 EC 规格), 必须如实回传,
            // 否则前端会显示"设置成功"而 EC 实际未变。
            var okGpu = GpuFanSetSpeed(fanSpeed);
            var okCpu = CpuFanSetSpeed(fanSpeed);

            if (okCpu && okGpu)
                return new CommandResult(true, "设置成功");

            return new CommandResult(false,
                $"设置失败: 转速 {fanSpeed * 100} RPM 被安全护栏拒绝(详见日志)");
        }

        return new CommandResult(false, "设置失败");
    }

    // 有意隐藏基类同名方法: 先调用 base.RemoveFanSpeed() 交还 EC 自动模式,
    // 再包装成前端需要的 CommandResult。加 new 明确这是有意为之, 不是漏写 override。
    public new CommandResult RemoveFanSpeed()
    {
        return RemoveFanSpeedCore(preserveAutoApplyOnBoot: false);
    }

    /// <summary>
    /// 正常退出、崩溃恢复、过温看门狗释放走这里：同样交还 EC，但保留用户勾选的
    /// 噪音封顶“启动时自动应用”。只有前端的主动交还/移除才走无参的公开版本。
    /// </summary>
    internal CommandResult RemoveFanSpeedPreservingAutoApply()
    {
        return RemoveFanSpeedCore(preserveAutoApplyOnBoot: true);
    }

    private CommandResult RemoveFanSpeedCore(bool preserveAutoApplyOnBoot)
    {
        if (!IsInitialized)
            return new CommandResult(false, "设置失败");

        // 交还结果必须如实回传: 失败时既不能撤封顶(温度墙还在限性能, 而转速上限会失去执行者),
        // 也不能让 EcGuard 以为已恢复 —— 证据文件由 Blding64 只在确认交还成功后删除。
        if (!base.RemoveFanSpeed())
            return new CommandResult(false, "交还 EC 失败：手动掩码未清除，风扇仍由软件接管");

        // 撤掉手动掩码 = 把转速交还 EC。此时封顶的转速上限已经没有执行者(没人写转速了),
        // 而温度墙还开着就会继续悄悄限性能 —— 用户点完「移除 / 交还 EC」只会觉得
        // "怎么反而更卡了"。收回口放在这里而不是各调用点: 曲线页三步与看板「移除」
        // 都要经过这个方法, 集中在这里才不会有漏网的入口。
        AutoFanControl.RevokeCeilingOnHandoff(preserveAutoApplyOnBoot);
        return new CommandResult(true, "设置成功");
    }

    [Obsolete("不推荐使用SetMaxFanSpeedSwitch")]
    public bool SetMaxFanSpeedSwitch(bool maxFanSpeedSwitch)
    {
        return MethodServices.SetValue(MethodName.MaxFanSpeedSwitch, (byte)(maxFanSpeedSwitch ? 1 : 0));
    }

    /// <summary>
    /// 强冷开关是否开启。**这是查询: 恒 Success = true, 取值在 Data** —— 与
    /// AutoFanControl.IsRunning 同一契约(见 docs/UI重构_最终方案_v4.md §14.11):
    /// `CommandResult.Success` 只表达"这次查询/命令本身成不成功", 业务取值一律进 Data。
    /// 别照抄旧写法(Success 与 Data 都传那个 bool): 它把取值塞进 Success, 而前端把
    /// `Success !== true` 当读取失败, 取值 false 时会被判成"读取失败"。
    /// </summary>
    public CommandResult GetMaxFanSpeedSwitch()
    {
        var res = MethodServices.GetValue<byte>(MethodName.MaxFanSpeedSwitch) == 1;
        return new CommandResult(true, "获取成功", res);
    }
}
