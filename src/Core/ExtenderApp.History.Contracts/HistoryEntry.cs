using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.History.Contracts;

/// <summary>
/// 描述插件提供的单条历史活动，不包含文件内容或业务运行状态。
/// </summary>
[BinaryObject]
public sealed record HistoryEntry
{
    /// <summary>
    /// 获取核心按实际提供者补充的插件标识。
    /// </summary>
    [BinaryMember(1)]
    public string? SourcePluginId { get; init; }

    /// <summary>
    /// 获取来源插件内稳定的记录标识。
    /// </summary>
    [BinaryMember(2, IsRequired = true)]
    public required string RecordId { get; init; }

    /// <summary>
    /// 获取所属的历史类别。
    /// </summary>
    [BinaryMember(3, IsRequired = true)]
    public required HistoryCategory Category { get; init; }

    /// <summary>
    /// 获取实际浏览、观看或下载完成的时间。
    /// </summary>
    [BinaryMember(4, IsRequired = true)]
    public required DateTimeOffset ActivityTime { get; init; }

    /// <summary>
    /// 获取此活动的展示名称。
    /// </summary>
    [BinaryMember(5, IsRequired = true)]
    public required string DisplayName { get; init; }

    /// <summary>
    /// 获取插件可提供且获准展示的文件路径，展示路径不授予文件读取权限。
    /// </summary>
    [BinaryMember(6)]
    public string? FilePath { get; init; }

    /// <summary>
    /// 获取插件确认的完成状态，未知或不适用时为空。
    /// </summary>
    [BinaryMember(7)]
    public bool? IsCompleted { get; init; }
}
