namespace JiaoLongControl.Server.Core.Utils;

/// <summary>
/// 启动时怎么处理噪音封顶的纯决策。抽出来是为了让「正常退出后恢复」「睡眠恢复不重放」
/// 「用户主动交还后绝不复活」这三种状态能被无硬件测试直接锁住。
/// </summary>
public static class StartupCeilingPolicy
{
    public static (bool ClearStaleHandoff, bool ApplySavedCeiling) Evaluate(
        bool isResume, bool ceilingEnabled, bool fanEnabled, bool autoApplyOnBoot)
    {
        // Fan.Enabled=false 是用户交还 EC 的明确证据；残留封顶不能反过来重新接管。
        var staleHandoff = ceilingEnabled && !fanEnabled;
        var applySaved = !isResume && !ceilingEnabled && !staleHandoff && autoApplyOnBoot;
        return (staleHandoff, applySaved);
    }
}
