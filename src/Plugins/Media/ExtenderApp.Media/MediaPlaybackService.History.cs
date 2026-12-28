using System.IO;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Media.Models;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Media;

/// <summary>
/// 管理播放偏好和观看记录，与会话切换共享提交顺序。
/// </summary>
public sealed partial class MediaPlaybackService : IWatchHistoryProvider, IHistoryPolicyProvider
{
    /// <summary>
    /// 偏好需要在下次提交时保存。
    /// </summary>
    private bool _settingsChanged;

    /// <summary>
    /// 存在尚未可靠保存的观看记录变更。
    /// </summary>
    private bool _historyChanged;

    #region 资料读写

    /// <summary>
    /// 按业务根类型读取资料，仅在文件明确不存在时首次初始化。
    /// </summary>
    /// <typeparam name="T">独立资料的根类型。</typeparam>
    /// <param name="token">读取取消令牌。</param>
    /// <returns>按用途读取的资料或首次使用的默认值。</returns>
    private async ValueTask<T> LoadAsync<T>(CancellationToken token) where T : class, IDataRoot, new()
    {
        var result = await _storage.LoadAsync<T>(T.Purpose, token);
        if (result.IsSuccess && result.Value != null)
            return result.Value;
        if (result.ErrorCode == StorageErrorCodes.StorageNotFound)
            return new T();
        throw new IOException(result.Message, result.ResultException);
    }

    /// <summary>
    /// 仅提交已变更的根，保存失败保留未提交内容。
    /// </summary>
    /// <param name="token">提交前允许取消的令牌。</param>
    /// <returns>资料提交任务。</returns>
    private async Task SaveChangesAsync(CancellationToken token)
    {
        if (_historyChanged)
        {
            var saved = await _storage.SaveAsync(MediaHistoryData.Purpose, _history, token);
            if (!saved.IsSuccess)
                throw new IOException(saved.Message, saved.ResultException);
            _historyChanged = false;
        }
        if (_settingsChanged)
        {
            var snapshot = _settings with { };
            var saved = await _storage.SaveAsync(MediaSettingsData.Purpose, snapshot, token);
            if (!saved.IsSuccess)
                throw new IOException(saved.Message, saved.ResultException);
            _settingsChanged = snapshot != _settings;
        }
    }

    /// <summary>
    /// 移除过期记录，同时禁止原会话关闭时重新写回。
    /// </summary>
    private void RemoveExpired()
    {
        if (_settings.HistoryRetentionDays is not int days)
            return;
        var now = DateTimeOffset.UtcNow;
        _historyChanged |= _history.Entries.RemoveAll(entry =>
        {
            if ((now - entry.LastWatchedTimeUtc).Days < days)
                return false;
            if (CurrentSession is { } active && string.Equals(entry.FilePath, active.File.FullName, StringComparison.OrdinalIgnoreCase))
                active.RecordHistory = false;
            return true;
        }) > 0;
    }

    /// <summary>
    /// 将有效观看位置合并到对应文件的唯一记录。
    /// </summary>
    /// <param name="session">刚结束的会话。</param>
    /// <param name="completed">是否自然播放结束。</param>
    /// <param name="position">引擎报告的实际位置。</param>
    private void RecordPosition(MediaPlaybackSession session, bool completed, long position)
    {
        if (!session.RecordHistory || !_settings.HistoryEnabled || _privacy.IsPrivateMode || (!completed && position <= 0))
            return;
        var file = session.File;
        var entry = _history.Entries.Find(e => string.Equals(e.FilePath, file.FullName, StringComparison.OrdinalIgnoreCase));
        if (entry == null)
        {
            entry = new() { RecordId = Guid.NewGuid(), FilePath = file.FullName };
            _history.Entries.Add(entry);
        }
        entry.FileLength = file.Length;
        entry.LastWriteTimeUtc = file.LastWriteTimeUtc;
        entry.LastWatchedTimeUtc = DateTimeOffset.UtcNow;
        entry.PositionMilliseconds = completed ? 0 : position;
        entry.IsCompleted = completed;
        _historyChanged = true;
    }

    #endregion

    /// <summary>
    /// 用户重新定位后核对文件大小和最后修改时间，成功提交前不改变当前记录。
    /// </summary>
    /// <param name="record">用户从观看记录中明确选择的原条目。</param>
    /// <param name="file">用户选择的本机媒体文件。</param>
    /// <returns>重新定位的提交结果。</returns>
    internal async ValueTask<Result> RelocateAsync(HistoryEntry record, FileInfo file)
    {
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            new Uri(file.FullName).IsUnc || new DriveInfo(file.Directory!.Root.FullName).DriveType == DriveType.Network)
            return Result.Failure("请选择本机普通文件。", errorCode: ErrorCodes.InvalidArgument);
        await _switch.WaitAsync();
        try
        {
            RemoveExpired();
            var entry = _history.Entries.Find(e => e.RecordId.ToString("D") == record.RecordId &&
                e.FilePath == record.FilePath && e.LastWatchedTimeUtc == record.ActivityTime);
            if (entry == null || _privacy.IsPrivateMode || !_settings.HistoryEnabled)
                return Result.Failure("记录已变化或当前不允许写入历史。", errorCode: ErrorCodes.PermissionDenied);
            file.Refresh();
            if (entry.FileLength != file.Length || entry.LastWriteTimeUtc != file.LastWriteTimeUtc)
                return Result.Failure("大小或修改时间与原文件不符。可单独打开新文件，不沿用原进度。",
                    errorCode: "media.player.file_changed");
            if (_history.Entries.Exists(other => other != entry && string.Equals(other.FilePath, file.FullName,
                StringComparison.OrdinalIgnoreCase)))
                return Result.Failure("新文件已有独立观看记录。", errorCode: "media.player.history_conflict");
            var snapshot = new MediaHistoryData
            {
                Entries = _history.Entries.Select(e => e == entry ? e with { FilePath = file.FullName } : e).ToList()
            };
            var result = await _storage.SaveAsync(MediaHistoryData.Purpose, snapshot);
            if (result.IsSuccess)
            {
                _history = snapshot;
                _historyChanged = false;
                if (CurrentSession is { } current && string.Equals(current.File.FullName, entry.FilePath,
                    StringComparison.OrdinalIgnoreCase))
                    current.RecordHistory = false;
            }
            return result;
        }
        finally
        {
            _switch.Release();
        }
    }

    #region 历史能力

    /// <summary>
    /// 按时间和记录标识返回获准查询的观看记录。
    /// </summary>
    /// <param name="category">观看类别。</param>
    /// <param name="startTime">起始时间，包含。</param>
    /// <param name="endTime">结束时间，不包含。</param>
    /// <param name="limit">最多返回条数。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>符合条件的观看记录。</returns>
    public async ValueTask<Result<HistoryEntry[]>> QueryAsync(HistoryCategory category,
        DateTimeOffset? startTime, DateTimeOffset? endTime, int limit, CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Watch || limit <= 0 || startTime >= endTime)
            return Result.Failure<HistoryEntry[]>("查询条件无效。", errorCode: ErrorCodes.InvalidArgument);
        await _switch.WaitAsync(cancellationToken);
        try
        {
            RemoveExpired();
            return Result.Success<HistoryEntry[]>(_history.Entries
                .Where(e => (!startTime.HasValue || e.LastWatchedTimeUtc >= startTime) &&
                            (!endTime.HasValue || e.LastWatchedTimeUtc < endTime))
                .OrderByDescending(e => e.LastWatchedTimeUtc).ThenBy(e => e.RecordId).Take(limit)
                .Select(e => new HistoryEntry
                {
                    Category = category, RecordId = e.RecordId.ToString("D"), FilePath = e.FilePath,
                    DisplayName = Path.GetFileName(e.FilePath), ActivityTime = e.LastWatchedTimeUtc,
                    IsCompleted = e.IsCompleted
                }).ToArray());
        }
        finally
        {
            _switch.Release();
        }
    }

    /// <summary>
    /// 查询观看记录保留设置。
    /// </summary>
    /// <param name="category">观看类别。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>当前策略。</returns>
    public ValueTask<Result<HistoryRetentionPolicy>> GetPolicyAsync(HistoryCategory category, CancellationToken cancellationToken = default) =>
        category == HistoryCategory.Watch
            ? Result.Success(new HistoryRetentionPolicy(_settings.HistoryEnabled, _settings.HistoryRetentionDays))
            : Result.Failure<HistoryRetentionPolicy>("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);

    /// <summary>
    /// 保存观看记录策略并移除已到期的记录。
    /// </summary>
    /// <param name="category">观看类别。</param>
    /// <param name="policy">用户确认的策略。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>提交结果。</returns>
    public async ValueTask<Result> SetPolicyAsync(HistoryCategory category, HistoryRetentionPolicy policy,
        CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Watch || policy == null)
            return Result.Failure("观看记录策略无效。", errorCode: ErrorCodes.InvalidArgument);
        await _switch.WaitAsync(cancellationToken);
        try
        {
            var settings = new MediaSettingsData
            {
                Volume = _settings.Volume, SpeedRatio = _settings.SpeedRatio, HistoryEnabled = policy.Enabled,
                HistoryRetentionDays = policy.Enabled ? policy.RetentionDays : _settings.HistoryRetentionDays
            };
            var result = await _storage.SaveAsync(MediaSettingsData.Purpose, settings, cancellationToken);
            if (!result.IsSuccess)
                return result;
            _settingsChanged = settings.SpeedRatio != _settings.SpeedRatio || settings.Volume != _settings.Volume;
            settings.SpeedRatio = _settings.SpeedRatio;
            settings.Volume = _settings.Volume;
            _settings = settings;
            if (!policy.Enabled && CurrentSession != null)
                CurrentSession.RecordHistory = false;
            RemoveExpired();
            if (!_historyChanged)
                return result;
            result = await _storage.SaveAsync(MediaHistoryData.Purpose, _history, cancellationToken);
            _historyChanged = !result.IsSuccess;
            return result;
        }
        finally
        {
            _switch.Release();
        }
    }

    /// <summary>
    /// 可靠清除观看历史和进度，保留播放列表与当前播放器。
    /// </summary>
    /// <param name="category">观看类别。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>清除结果。</returns>
    public async ValueTask<Result> ClearHistoryAsync(HistoryCategory category, CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Watch)
            return Result.Failure("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);
        await _switch.WaitAsync(cancellationToken);
        try
        {
            var history = new MediaHistoryData();
            var result = await _storage.SaveAsync(MediaHistoryData.Purpose, history, cancellationToken);
            if (result.IsSuccess)
            {
                _history = history;
                _historyChanged = false;
                if (CurrentSession != null)
                    CurrentSession.RecordHistory = false;
                await _dispatcher.InvokeAsync(() =>
                {
                    foreach (var media in MediaInfos)
                        media.MediaWatchedPosition = 0;
                });
            }
            return result;
        }
        finally
        {
            _switch.Release();
        }
    }

    #endregion
}
