using System.IO;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.FileManager;

/// <summary>
/// 本机浏览记录策略。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class BrowseSettingsData : IDataRoot
{
    public static string Purpose => "settings";

    [BinaryMember(1)]
    public bool Enabled { get; set; } = true;

    [BinaryMember(2)]
    public int? RetentionDays { get; set; } = 30;

    /// <summary>
    /// 检查浏览记录的保存期限。
    /// </summary>
    /// <returns>长期或正整数天数时返回真。</returns>
    public bool IsValidForStorage() => RetentionDays is null or > 0;
}

/// <summary>
/// 按文件合并的最近浏览记录。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class BrowseHistoryData : IDataRoot
{
    public static string Purpose => "history";

    [BinaryMember(1, IsRequired = true)]
    public List<BrowseEntryData> Entries { get; set; } = [];

    /// <summary>
    /// 校验记录身份、完整路径与访问时间。
    /// </summary>
    /// <returns>资料是否有效。</returns>
    public bool IsValidForStorage()
    {
        var ids = new HashSet<Guid>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return Entries != null && Entries.All(e => e != null && e.RecordId != Guid.Empty &&
            ids.Add(e.RecordId) && !string.IsNullOrEmpty(e.FilePath) && Path.IsPathFullyQualified(e.FilePath) &&
            paths.Add(e.FilePath) && e.LastVisitUtc != default);
    }
}

/// <summary>
/// 用户主动选择过的文件和最近访问时间。
/// </summary>
[BinaryObject]
internal sealed record BrowseEntryData
{
    [BinaryMember(1, IsRequired = true)]
    public Guid RecordId { get; set; }

    [BinaryMember(2, IsRequired = true)]
    public string FilePath { get; set; } = null!;

    [BinaryMember(3, IsRequired = true)]
    public DateTimeOffset LastVisitUtc { get; set; }
}

/// <summary>
/// 插件独立维护的文件浏览策略和历史。
/// </summary>
/// <param name="storage">当前插件资料服务。</param>
/// <param name="privacy">宿主无痕状态。</param>
internal sealed class BrowseHistory(IPluginDataStorage storage, IPrivacyContext privacy)
    : IPluginLifecycle, IBrowseHistoryProvider, IHistoryPolicyProvider
{
    /// <summary>
    /// 串行处理同一插件的清除、历史更新和策略提交。
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 当前生效的浏览策略。
    /// </summary>
    private BrowseSettingsData _settings = null!;

    /// <summary>
    /// 当前可查询的文件记录。
    /// </summary>
    private BrowseHistoryData _history = null!;

    /// <summary>
    /// 最近一次修改是否仍待提交。
    /// </summary>
    private bool _changed;

    #region 读取和保存

    /// <summary>
    /// 读取策略和文件记录，剔除到期项。
    /// </summary>
    /// <param name="cancellationToken">插件启动令牌。</param>
    /// <returns>读取任务。</returns>
    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        _settings = await LoadAsync<BrowseSettingsData>(cancellationToken);
        _history = await LoadAsync<BrowseHistoryData>(cancellationToken);
        Expire();
    }

    /// <summary>
    /// 退出时仅重试未提交的修改。
    /// </summary>
    /// <param name="cancellationToken">退出令牌。</param>
    /// <returns>保存结果，失败时保留插件以供重试。</returns>
    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var result = await SaveAsync(cancellationToken);
            if (!result.IsSuccess)
                throw new IOException(result.Message, result.ResultException);
        }
        finally
        {
            _gate.Release();
        }
    }


    /// <summary>
    /// 使用根类型的稳定用途读取资料。
    /// </summary>
    /// <typeparam name="T">资料根类型。</typeparam>
    /// <param name="token">读取取消令牌。</param>
    /// <returns>按用途读取的资料或首次使用的默认值。</returns>
    private async ValueTask<T> LoadAsync<T>(CancellationToken token) where T : class, IDataRoot, new()
    {
        var result = await storage.LoadAsync<T>(T.Purpose, token);
        if (result.IsSuccess && result.Value != null)
            return result.Value;
        if (result.ErrorCode == StorageErrorCodes.StorageNotFound)
            return new T();
        throw new IOException(result.Message, result.ResultException);
    }

    /// <summary>
    /// 可靠保存当前浏览记录。
    /// </summary>
    /// <param name="token">提交前的取消令牌。</param>
    /// <returns>保存结果。</returns>
    private async ValueTask<Result> SaveAsync(CancellationToken token)
    {
        if (!_changed)
            return Result.Success();
        var result = await storage.SaveAsync(BrowseHistoryData.Purpose, _history, token);
        _changed = !result.IsSuccess;
        return result;
    }

    /// <summary>
    /// 清理达到当前保留期限的记录。
    /// </summary>
    private void Expire()
    {
        if (_settings.RetentionDays is int days)
        {
            var now = DateTimeOffset.UtcNow;
            _changed |= _history.Entries.RemoveAll(e => (now - e.LastVisitUtc).Days >= days) > 0;
        }
    }

    /// <summary>
    /// 记录用户主动打开的文件，不记录目录中仅被列举的条目。
    /// </summary>
    /// <param name="path">本机文件完整路径。</param>
    /// <returns>浏览记录保存结果。</returns>
    internal async Task<Result> VisitAsync(string path)
    {
        if (privacy.IsPrivateMode || !_settings.Enabled)
            return Result.Success();
        await _gate.WaitAsync();
        try
        {
            if (privacy.IsPrivateMode || !_settings.Enabled)
                return Result.Success();
            Expire();
            var entry = _history.Entries.Find(e => string.Equals(e.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
            {
                entry = new() { RecordId = Guid.NewGuid(), FilePath = path };
                _history.Entries.Add(entry);
            }
            entry.LastVisitUtc = DateTimeOffset.UtcNow;
            _changed = true;
            return await SaveAsync(CancellationToken.None);
        }
        finally
        {
            _gate.Release();
        }
    }

    #endregion

    /// <summary>
    /// 按用户重新选定的文件修改原条目，保留原访问时间和标识。
    /// </summary>
    /// <param name="original">原记录中的完整路径。</param>
    /// <param name="replacement">用户明确确认的本机文件。</param>
    /// <returns>路径替换的保存结果。</returns>
    internal async Task<Result> RelocateAsync(string original, FileInfo replacement)
    {
        if (!replacement.Exists || replacement.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            new Uri(replacement.FullName).IsUnc || new DriveInfo(replacement.Directory!.Root.FullName).DriveType == DriveType.Network)
            return Result.Failure("请选择本机普通文件。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync();
        try
        {
            Expire();
            var entry = _history.Entries.Find(e => e.FilePath == original);
            if (entry == null || privacy.IsPrivateMode || !_settings.Enabled)
                return Result.Failure("记录已过期或当前不允许修改历史。", errorCode: ErrorCodes.PermissionDenied);
            if (_history.Entries.Exists(e => e != entry &&
                string.Equals(e.FilePath, replacement.FullName, StringComparison.OrdinalIgnoreCase)))
                return Result.Failure("目标文件已有浏览记录。", errorCode: ErrorCodes.InvalidArgument);
            var snapshot = new BrowseHistoryData
            {
                Entries = _history.Entries.Select(e => e == entry ? e with { FilePath = replacement.FullName } : e).ToList()
            };
            var result = await storage.SaveAsync(BrowseHistoryData.Purpose, snapshot);
            if (result.IsSuccess)
            {
                _history = snapshot;
                _changed = false;
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    #region 查询与隐私设置

    /// <summary>
    /// 查询本机最近浏览过的文件。
    /// </summary>
    /// <param name="category">浏览类别。</param>
    /// <param name="startTime">起始时间，包含。</param>
    /// <param name="endTime">结束时间，不包含。</param>
    /// <param name="limit">条数上限。</param>
    /// <param name="cancellationToken">查询取消令牌。</param>
    /// <returns>按时间降序排列的浏览记录。</returns>
    public async ValueTask<Result<HistoryEntry[]>> QueryAsync(HistoryCategory category,
        DateTimeOffset? startTime, DateTimeOffset? endTime, int limit, CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Browse || limit <= 0 || startTime >= endTime)
            return Result.Failure<HistoryEntry[]>("查询条件无效。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Expire();
            return Result.Success<HistoryEntry[]>(_history.Entries
                .Where(e => (!startTime.HasValue || e.LastVisitUtc >= startTime) && (!endTime.HasValue || e.LastVisitUtc < endTime))
                .OrderByDescending(e => e.LastVisitUtc).ThenBy(e => e.RecordId).Take(limit)
                .Select(e => new HistoryEntry
                {
                    Category = category, RecordId = e.RecordId.ToString("D"), FilePath = e.FilePath,
                    DisplayName = Path.GetFileName(e.FilePath), ActivityTime = e.LastVisitUtc
                }).ToArray());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 返回生效中的浏览策略。
    /// </summary>
    /// <param name="category">浏览类别。</param>
    /// <param name="cancellationToken">查询取消令牌。</param>
    /// <returns>当前保存策略。</returns>
    public ValueTask<Result<HistoryRetentionPolicy>> GetPolicyAsync(HistoryCategory category, CancellationToken cancellationToken = default) =>
        category == HistoryCategory.Browse
            ? Result.Success(new HistoryRetentionPolicy(_settings.Enabled, _settings.RetentionDays))
            : Result.Failure<HistoryRetentionPolicy>("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);

    /// <summary>
    /// 提交浏览策略，关闭时保留原期限。
    /// </summary>
    /// <param name="category">浏览类别。</param>
    /// <param name="policy">用户确认的策略。</param>
    /// <param name="cancellationToken">提交取消令牌。</param>
    /// <returns>提交结果。</returns>
    public async ValueTask<Result> SetPolicyAsync(HistoryCategory category, HistoryRetentionPolicy policy,
        CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Browse || policy == null)
            return Result.Failure("浏览记录策略无效。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var settings = new BrowseSettingsData
            {
                Enabled = policy.Enabled, RetentionDays = policy.Enabled ? policy.RetentionDays : _settings.RetentionDays
            };
            var result = await storage.SaveAsync(BrowseSettingsData.Purpose, settings, cancellationToken);
            if (!result.IsSuccess)
                return result;
            _settings = settings;
            Expire();
            return await SaveAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 清除全部浏览历史，不操作文件。
    /// </summary>
    /// <param name="category">浏览类别。</param>
    /// <param name="cancellationToken">提交取消令牌。</param>
    /// <returns>清除结果。</returns>
    public async ValueTask<Result> ClearHistoryAsync(HistoryCategory category, CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Browse)
            return Result.Failure("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var empty = new BrowseHistoryData();
            var result = await storage.SaveAsync(BrowseHistoryData.Purpose, empty, cancellationToken);
            if (result.IsSuccess)
            {
                _history = empty;
                _changed = false;
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    #endregion
}
