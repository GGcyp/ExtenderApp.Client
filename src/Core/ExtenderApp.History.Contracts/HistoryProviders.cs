using ExtenderApp.Contracts;

using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.History.Contracts;

/// <summary>
/// 历史提供者声明和核心发现共同使用的操作标识。
/// </summary>
public static class HistoryCapabilities
{
    /// <summary>
    /// 查询文件浏览记录。
    /// </summary>
    public const string BrowseQuery = "history.browse.query";

    /// <summary>
    /// 查询视频观看记录。
    /// </summary>
    public const string WatchQuery = "history.watch.query";

    /// <summary>
    /// 查询已完成下载记录。
    /// </summary>
    public const string DownloadQuery = "history.download.query";
}

/// <summary>
/// 由维护文件浏览记录的插件提供查询能力。
/// </summary>
[PluginContract("history.browse", "1.0")]
public interface IBrowseHistoryProvider
{
    /// <summary>
    /// 查询时间范围内仍有效的文件浏览记录，排除过期和已清除的记录。
    /// </summary>
    /// <param name="category">授权目标，必须为文件浏览类别。</param>
    /// <param name="startTime">包含在查询范围内的起始时间，空值表示不设下限。</param>
    /// <param name="endTime">不包含在查询范围内的结束时间，空值表示不设上限。</param>
    /// <param name="limit">按活动时间降序、记录标识升序排列后最多返回的条数。</param>
    /// <param name="cancellationToken">本次查询的取消令牌。</param>
    /// <returns>符合条件的记录列表或查询失败结果。</returns>
    [PluginCapability(HistoryCapabilities.BrowseQuery, PluginPermissions.HistoryQuery)]
    ValueTask<Result<HistoryEntry[]>> QueryAsync(
        [PluginResource(PluginPermissions.HistoryQuery, ResourceType.History)] HistoryCategory category,
        DateTimeOffset? startTime,
        DateTimeOffset? endTime,
        int limit,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 由维护视频观看记录的插件提供查询能力。
/// </summary>
[PluginContract("history.watch", "1.0")]
public interface IWatchHistoryProvider
{
    /// <summary>
    /// 查询时间范围内仍有效的视频观看记录，排除过期和已清除的记录。
    /// </summary>
    /// <param name="category">授权目标，必须为视频观看类别。</param>
    /// <param name="startTime">包含在查询范围内的起始时间，空值表示不设下限。</param>
    /// <param name="endTime">不包含在查询范围内的结束时间，空值表示不设上限。</param>
    /// <param name="limit">按活动时间降序、记录标识升序排列后最多返回的条数。</param>
    /// <param name="cancellationToken">本次查询的取消令牌。</param>
    /// <returns>符合条件的记录列表或查询失败结果。</returns>
    [PluginCapability(HistoryCapabilities.WatchQuery, PluginPermissions.HistoryQuery)]
    ValueTask<Result<HistoryEntry[]>> QueryAsync(
        [PluginResource(PluginPermissions.HistoryQuery, ResourceType.History)] HistoryCategory category,
        DateTimeOffset? startTime,
        DateTimeOffset? endTime,
        int limit,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 由维护已完成下载记录的插件提供查询能力。
/// </summary>
[PluginContract("history.download", "1.0")]
public interface IDownloadHistoryProvider
{
    /// <summary>
    /// 查询时间范围内仍有效的已完成下载记录，排除过期和已清除的记录。
    /// </summary>
    /// <param name="category">授权目标，必须为已完成下载类别。</param>
    /// <param name="startTime">包含在查询范围内的起始时间，空值表示不设下限。</param>
    /// <param name="endTime">不包含在查询范围内的结束时间，空值表示不设上限。</param>
    /// <param name="limit">按活动时间降序、记录标识升序排列后最多返回的条数。</param>
    /// <param name="cancellationToken">本次查询的取消令牌。</param>
    /// <returns>符合条件的记录列表或查询失败结果。</returns>
    [PluginCapability(HistoryCapabilities.DownloadQuery, PluginPermissions.HistoryQuery)]
    ValueTask<Result<HistoryEntry[]>> QueryAsync(
        [PluginResource(PluginPermissions.HistoryQuery, ResourceType.History)] HistoryCategory category,
        DateTimeOffset? startTime,
        DateTimeOffset? endTime,
        int limit,
        CancellationToken cancellationToken = default);
}
