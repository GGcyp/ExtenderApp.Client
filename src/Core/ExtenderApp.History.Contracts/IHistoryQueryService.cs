using ExtenderApp.Contracts;

using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.History.Contracts;

/// <summary>
/// 区分由不同插件维护、分别授权的活动类别。
/// </summary>
public enum HistoryCategory
{
    /// <summary>
    /// 文件浏览。
    /// </summary>
    Browse,

    /// <summary>
    /// 视频观看。
    /// </summary>
    Watch,

    /// <summary>
    /// 已完成的下载。
    /// </summary>
    Download
}

/// <summary>
/// 指定查询范围，调用身份由核心从本次调用上下文取得。
/// </summary>
public sealed class HistoryQuery
{
    /// <summary>
    /// 获取明确请求的历史类别，至少指定一类。
    /// </summary>
    public required IReadOnlyList<HistoryCategory> Categories { get; init; }

    /// <summary>
    /// 获取包含在查询范围内的起始时间，空值表示不限。
    /// </summary>
    public DateTimeOffset? StartTime { get; init; }

    /// <summary>
    /// 获取不包含在查询范围内的结束时间，空值表示不限。
    /// </summary>
    public DateTimeOffset? EndTime { get; init; }

    /// <summary>
    /// 获取全局最多返回的记录数，默认为 20，允许 1 至 100。
    /// </summary>
    public int Limit { get; init; } = 20;
}

/// <summary>
/// 供首页、内部助手和外部 Agent 通过核心查询最近活动。
/// </summary>
public interface IHistoryQueryService
{
    /// <summary>
    /// 汇总请求范围内获准读取的记录，按活动时间从新到旧返回。
    /// </summary>
    /// <param name="query">历史类别、时间范围及数量限制。</param>
    /// <param name="cancellationToken">本次查询的取消令牌。</param>
    /// <returns>查询结果及各来源状态，查询条件无效时返回失败。</returns>
    ValueTask<Result<HistoryQueryResult>> QueryAsync(HistoryQuery query, CancellationToken cancellationToken = default);
}
