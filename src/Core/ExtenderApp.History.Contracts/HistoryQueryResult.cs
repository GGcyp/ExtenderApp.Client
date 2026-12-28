using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.History.Contracts;

/// <summary>
/// 表示单类历史的查询状态，区分成功但无记录与未能获得记录。
/// </summary>
public enum HistorySourceStatus
{
    /// <summary>
    /// 未找到可用的查询来源。
    /// </summary>
    Unavailable,

    /// <summary>
    /// 已成功查询，允许没有匹配的记录。
    /// </summary>
    Success,

    /// <summary>
    /// 未获准读取该类别。
    /// </summary>
    Denied,

    /// <summary>
    /// 查询来源失败或结果无效。
    /// </summary>
    Failed
}

/// <summary>
/// 描述一次查询返回的活动及各请求类别的处理结果。
/// </summary>
public sealed class HistoryQueryResult
{
    /// <summary>
    /// 获取按全局顺序截取的历史记录。
    /// </summary>
    public required IReadOnlyList<HistoryEntry> Items { get; init; }

    /// <summary>
    /// 获取各请求类别对应的来源状态。
    /// </summary>
    public required IReadOnlyDictionary<HistoryCategory, HistorySourceStatus> Sources { get; init; }

    /// <summary>
    /// 获取是否所有请求的类别均成功返回。
    /// </summary>
    public bool IsComplete => Sources.Count != 0 && Sources.Values.All(status => status == HistorySourceStatus.Success);
}
