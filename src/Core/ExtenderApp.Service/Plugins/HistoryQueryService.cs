using ExtenderApp.History.Contracts;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 按请求类别汇总已授权的历史结果，不持有插件实例或历史副本。
/// </summary>
internal sealed class HistoryQueryService : IHistoryQueryService
{
    /// <summary>
    /// 保留当前调用方身份的能力入口。
    /// </summary>
    private readonly CapabilityService _capabilities;

    /// <summary>
    /// 为宿主界面提供用户会话下的历史查询。
    /// </summary>
    /// <param name="plugins">宿主插件服务。</param>
    public HistoryQueryService(PluginService plugins) : this(plugins.UserCapabilities)
    {
    }

    /// <summary>
    /// 将查询绑定至实际发起调用的插件或宿主。
    /// </summary>
    /// <param name="capabilities">当前调用方的能力入口。</param>
    internal HistoryQueryService(CapabilityService capabilities)
    {
        _capabilities = capabilities;
    }

    #region 分类查询与汇总

    /// <summary>
    /// 校验查询条件并返回各请求类别的查询结果。
    /// </summary>
    /// <param name="query">指定查询类别、时间范围及数量上限。</param>
    /// <param name="cancellationToken">本次查询的取消令牌。</param>
    /// <returns>条件无效时返回失败，来源不可用时返回不完整的查询结果。</returns>
    public async ValueTask<Result<HistoryQueryResult>> QueryAsync(HistoryQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (query?.Categories is not { Count: > 0 })
            return Result.Failure<HistoryQueryResult>("请指定要查询的历史类别。", errorCode: ErrorCodes.InvalidArgument);
        if (query.Limit is < 1 or > 100)
            return Result.Failure<HistoryQueryResult>("历史记录数量须在 1 至 100 之间。", errorCode: ErrorCodes.InvalidArgument);
        if (query.StartTime >= query.EndTime)
            return Result.Failure<HistoryQueryResult>("起始时间须早于结束时间。", errorCode: ErrorCodes.InvalidArgument);

        var statuses = new Dictionary<HistoryCategory, HistorySourceStatus>();
        foreach (var category in query.Categories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Enum.IsDefined(category))
                return Result.Failure<HistoryQueryResult>("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);
            statuses.TryAdd(category, HistorySourceStatus.Unavailable);
        }

        var items = new List<HistoryEntry>();
        foreach (var category in statuses.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selection = await _capabilities.SelectHistoryAsync(category, cancellationToken);
            if (!selection.IsSuccess)
            {
                statuses[category] = FailureStatus(selection.ErrorCode);
                continue;
            }

            string pluginId = selection.Value!;
            var result = await QuerySourceAsync(category, pluginId, query, cancellationToken);
            if (!result.IsSuccess)
            {
                statuses[category] = FailureStatus(result.ErrorCode);
                continue;
            }

            if (result.Value == null)
            {
                statuses[category] = HistorySourceStatus.Failed;
                continue;
            }

            int start = items.Count;
            statuses[category] = HistorySourceStatus.Success;
            foreach (var entry in result.Value)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry == null || entry.Category != category || string.IsNullOrWhiteSpace(entry.RecordId))
                {
                    items.RemoveRange(start, items.Count - start);
                    statuses[category] = HistorySourceStatus.Failed;
                    break;
                }
                if (entry.ActivityTime < query.StartTime || entry.ActivityTime >= query.EndTime)
                    continue;

                items.Add(entry with { SourcePluginId = pluginId });
                if (items.Count - start == query.Limit)
                    break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        items.Sort(static (left, right) =>
        {
            int order = right.ActivityTime.CompareTo(left.ActivityTime);
            if (order != 0)
                return order;
            order = string.CompareOrdinal(left.SourcePluginId, right.SourcePluginId);
            return order != 0 ? order : string.CompareOrdinal(left.RecordId, right.RecordId);
        });
        if (items.Count > query.Limit)
            items.RemoveRange(query.Limit, items.Count - query.Limit);
        return Result.Success(new HistoryQueryResult { Items = items, Sources = statuses });
    }

    /// <summary>
    /// 统一解释提供者选择和实际查询的失败原因。
    /// </summary>
    /// <param name="errorCode">选择或调用返回的错误码。</param>
    /// <returns>当前类别对应的查询状态。</returns>
    private static HistorySourceStatus FailureStatus(string? errorCode) => errorCode switch
    {
        ErrorCodes.PermissionDenied => HistorySourceStatus.Denied,
        ErrorCodes.PluginDisabled or ErrorCodes.CapabilityNotFound => HistorySourceStatus.Unavailable,
        _ => HistorySourceStatus.Failed
    };

    /// <summary>
    /// 使用该类别对应的公开接口，仅向选定的插件发起查询。
    /// </summary>
    /// <param name="category">已校验的历史类别。</param>
    /// <param name="pluginId">该类别实际提供者的标识。</param>
    /// <param name="query">时间范围和数量上限。</param>
    /// <param name="cancellationToken">本次查询的取消令牌。</param>
    /// <returns>该来源逐次授权后的查询结果。</returns>
    private ValueTask<Result<HistoryEntry[]>> QuerySourceAsync(HistoryCategory category,
        string pluginId, HistoryQuery query, CancellationToken cancellationToken) => category switch
    {
        HistoryCategory.Browse => _capabilities.Get<IBrowseHistoryProvider>(pluginId)
            .QueryAsync(category, query.StartTime, query.EndTime, query.Limit, cancellationToken),
        HistoryCategory.Watch => _capabilities.Get<IWatchHistoryProvider>(pluginId)
            .QueryAsync(category, query.StartTime, query.EndTime, query.Limit, cancellationToken),
        HistoryCategory.Download => _capabilities.Get<IDownloadHistoryProvider>(pluginId)
            .QueryAsync(category, query.StartTime, query.EndTime, query.Limit, cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    #endregion
}
