using ExtenderApp.History.Contracts;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Abstract;

/// <summary>
/// 为宿主设置窗口提供隐私管理入口，不向 Agent 提供策略修改或清除能力。
/// </summary>
public interface IHistoryPrivacyService
{
    /// <summary>
    /// 获取或设置仅在本次宿主运行期间有效的无痕状态。
    /// </summary>
    bool IsPrivateMode { get; set; }

    /// <summary>
    /// 读取插件正在使用的保存策略。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>当前策略或读取失败原因。</returns>
    ValueTask<Result<HistoryRetentionPolicy>> GetPolicyAsync(
        HistoryCategory category,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 应用保存策略，关闭记录时保留已有历史，缩短期限时清理过期记录。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="policy">用户选择的保存策略。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>策略是否成功应用。</returns>
    ValueTask<Result> SetPolicyAsync(
        HistoryCategory category,
        HistoryRetentionPolicy policy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 清除该类别的全部历史和关联续播位置，保留用户文件、播放列表和运行任务。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>清除结果，旧会话和排队写入不得恢复清除的记录。</returns>
    ValueTask<Result> ClearHistoryAsync(
        HistoryCategory category,
        CancellationToken cancellationToken = default);
}
