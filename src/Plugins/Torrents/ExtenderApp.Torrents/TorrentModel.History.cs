using System.IO;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Torrents.Models;

namespace ExtenderApp.Torrents;

/// <summary>
/// 按已校验的单个文件记录完成历史，移除任务不触及历史。
/// </summary>
internal sealed partial class TorrentModel : IDownloadHistoryProvider, IHistoryPolicyProvider
{
    /// <summary>
    /// 只在文件首次完成校验时记录，关闭记录或无痕期间同样消费完成通知。
    /// </summary>
    /// <param name="item">当前下载任务。</param>
    private void CheckCompletedFiles(TorrentInfo item)
    {
        foreach (var selection in item.Data.Files)
        {
            int index = selection.FileIndex;
            var file = item.Manager!.Files[index];
            if (!file.BitField.AllTrue || !item.CompletedFiles.Add(index) ||
                !_settings.HistoryEnabled || _privacy.IsPrivateMode ||
                _history.Entries.Exists(e => e.TaskId == item.Data.TaskId && e.FileIndex == index))
                continue;
            _history.Entries.Add(new()
            {
                RecordId = Guid.NewGuid(), TaskId = item.Data.TaskId, FileIndex = index,
                FilePath = file.FullPath, FileLength = file.Length, CompletedTimeUtc = DateTimeOffset.UtcNow
            });
            _historyChanged = true;
        }
    }

    /// <summary>
    /// 按实际经过的天数清除到期的完成记录。
    /// </summary>
    private void ExpireHistory()
    {
        if (_settings.HistoryRetentionDays is not int days)
            return;
        var now = DateTimeOffset.UtcNow;
        _historyChanged |= _history.Entries.RemoveAll(e => (now - e.CompletedTimeUtc).Days >= days) > 0;
    }

    /// <summary>
    /// 查询已完成且未到期的文件记录。
    /// </summary>
    /// <param name="category">下载历史类别。</param>
    /// <param name="startTime">包含的起始时间。</param>
    /// <param name="endTime">不包含的结束时间。</param>
    /// <param name="limit">记录条数上限。</param>
    /// <param name="cancellationToken">查询取消令牌。</param>
    /// <returns>按时间降序排列的文件记录。</returns>
    public async ValueTask<Result<HistoryEntry[]>> QueryAsync(HistoryCategory category,
        DateTimeOffset? startTime, DateTimeOffset? endTime, int limit, CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Download || limit <= 0 || startTime >= endTime)
            return Result.Failure<HistoryEntry[]>("查询条件无效。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ExpireHistory();
            return Result.Success<HistoryEntry[]>(_history.Entries
                .Where(e => (!startTime.HasValue || e.CompletedTimeUtc >= startTime) &&
                            (!endTime.HasValue || e.CompletedTimeUtc < endTime))
                .OrderByDescending(e => e.CompletedTimeUtc).ThenBy(e => e.RecordId).Take(limit)
                .Select(e => new HistoryEntry
                {
                    Category = category, RecordId = e.RecordId.ToString("D"), FilePath = e.FilePath,
                    DisplayName = Path.GetFileName(e.FilePath), ActivityTime = e.CompletedTimeUtc, IsCompleted = true
                }).ToArray());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 查询下载记录策略。
    /// </summary>
    /// <param name="category">下载历史类别。</param>
    /// <param name="cancellationToken">查询取消令牌。</param>
    /// <returns>当前策略。</returns>
    public ValueTask<Result<HistoryRetentionPolicy>> GetPolicyAsync(HistoryCategory category, CancellationToken cancellationToken = default) =>
        category == HistoryCategory.Download
            ? Result.Success(new HistoryRetentionPolicy(_settings.HistoryEnabled, _settings.HistoryRetentionDays))
            : Result.Failure<HistoryRetentionPolicy>("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);

    /// <summary>
    /// 保存下载历史开关和保留期限。
    /// </summary>
    /// <param name="category">下载历史类别。</param>
    /// <param name="policy">新的保留策略。</param>
    /// <param name="cancellationToken">提交取消令牌。</param>
    /// <returns>提交结果。</returns>
    public async ValueTask<Result> SetPolicyAsync(HistoryCategory category, HistoryRetentionPolicy policy,
        CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Download || policy == null)
            return Result.Failure("下载记录策略无效。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var settings = _settings with
            {
                HistoryEnabled = policy.Enabled,
                HistoryRetentionDays = policy.Enabled ? policy.RetentionDays : _settings.HistoryRetentionDays
            };
            var result = await _storage.SaveAsync(TorrentSettingsData.Purpose, settings, cancellationToken);
            if (!result.IsSuccess)
                return result;
            _settings = settings;
            ExpireHistory();
            if (!_historyChanged)
                return result;
            result = await _storage.SaveAsync(TorrentHistoryData.Purpose, _history, cancellationToken);
            _historyChanged = !result.IsSuccess;
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 只清除下载记录，保留用户文件和任务参数。
    /// </summary>
    /// <param name="category">下载历史类别。</param>
    /// <param name="cancellationToken">提交取消令牌。</param>
    /// <returns>清除结果。</returns>
    public async ValueTask<Result> ClearHistoryAsync(HistoryCategory category, CancellationToken cancellationToken = default)
    {
        if (category != HistoryCategory.Download)
            return Result.Failure("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var history = new TorrentHistoryData();
            var result = await _storage.SaveAsync(TorrentHistoryData.Purpose, history, cancellationToken);
            if (result.IsSuccess)
            {
                _history = history;
                _historyChanged = false;
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }
}
