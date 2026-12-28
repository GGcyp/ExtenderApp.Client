using ExtenderApp.Contracts;

using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.History.Contracts;

/// <summary>
/// 由历史所属插件实现，管理本插件的保存策略和清除操作。
/// </summary>
[PluginContract("history.policy", "1.0")]
public interface IHistoryPolicyProvider
{
    /// <summary>
    /// 读取插件正在使用的保存策略。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>当前策略或读取失败原因。</returns>
    [PluginCapability(PluginPermissions.HistoryPolicyRead, PluginPermissions.HistoryPolicyRead)]
    ValueTask<Result<HistoryRetentionPolicy>> GetPolicyAsync(
        [PluginResource(PluginPermissions.HistoryPolicyRead, ResourceType.History)] HistoryCategory category,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 应用保存策略，关闭记录时保留已有历史，缩短期限时清理过期记录。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="policy">用户选择的保存策略。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>策略是否成功应用。</returns>
    [PluginCapability(PluginPermissions.HistoryPolicyWrite, PluginPermissions.HistoryPolicyWrite)]
    ValueTask<Result> SetPolicyAsync(
        [PluginResource(PluginPermissions.HistoryPolicyWrite, ResourceType.History)] HistoryCategory category,
        HistoryRetentionPolicy policy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 清除该类别的全部历史和关联续播位置，保留用户文件、播放列表和运行任务。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>清除结果，旧会话和排队写入不得恢复清除的记录。</returns>
    [PluginCapability(PluginPermissions.HistoryClear, PluginPermissions.HistoryClear)]
    ValueTask<Result> ClearHistoryAsync(
        [PluginResource(PluginPermissions.HistoryClear, ResourceType.History)] HistoryCategory category,
        CancellationToken cancellationToken = default);
}
