using System.IO;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Torrents.Contracts;
using ExtenderApp.Torrents.Models;
using MonoTorrent.Client;

namespace ExtenderApp.Torrents;

/// <summary>
/// 按原提供者和任务标识执行查询与控制。
/// </summary>
internal sealed partial class TorrentModel
{
    #region 任务查询

    /// <summary>
    /// 返回当前任务快照。
    /// </summary>
    /// <param name="cancellationToken">查询取消令牌。</param>
    /// <returns>当前任务列表。</returns>
    public async ValueTask<Result<TorrentTaskInfo[]>> GetTasksAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return Result.Success<TorrentTaskInfo[]>(_tasks.Select(t => t.Snapshot(PluginId, false)).ToArray());
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 查询指定的下载任务。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">查询取消令牌。</param>
    /// <returns>任务快照。</returns>
    public async ValueTask<Result<TorrentTaskInfo>> GetStatusAsync(PluginTaskId taskId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return taskId.PluginId == PluginId && _tasks.Find(t => t.Data.TaskId == taskId.TaskId) is { } item
                ? Result.Success(item.Snapshot(PluginId, true))
                : Result.Failure<TorrentTaskInfo>("下载任务不存在。", errorCode: "torrents.task_not_found");
        }
        finally
        {
            _gate.Release();
        }
    }

    #endregion

    #region 任务操作

    /// <summary>
    /// 暂停任务。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">等待操作的取消令牌。</param>
    /// <returns>引擎处理及资料提交结果。</returns>
    public ValueTask<Result> PauseAsync(PluginTaskId taskId, CancellationToken cancellationToken = default) =>
        ChangeAsync(taskId, nameof(PauseAsync), cancellationToken);

    /// <summary>
    /// 继续任务。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">等待操作的取消令牌。</param>
    /// <returns>引擎处理及资料提交结果。</returns>
    public ValueTask<Result> ResumeAsync(PluginTaskId taskId, CancellationToken cancellationToken = default) =>
        ChangeAsync(taskId, nameof(ResumeAsync), cancellationToken);

    /// <summary>
    /// 取消任务并保留文件。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">等待操作的取消令牌。</param>
    /// <returns>引擎处理及资料提交结果。</returns>
    public ValueTask<Result> CancelAsync(PluginTaskId taskId, CancellationToken cancellationToken = default) =>
        ChangeAsync(taskId, nameof(CancelAsync), cancellationToken);

    /// <summary>
    /// 移除任务并保留文件。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">等待操作的取消令牌。</param>
    /// <returns>引擎处理及资料提交结果。</returns>
    public ValueTask<Result> RemoveAsync(PluginTaskId taskId, CancellationToken cancellationToken = default) =>
        ChangeAsync(taskId, nameof(RemoveAsync), cancellationToken);

    /// <summary>
    /// 调整文件选择及优先级。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="fileIndex">文件索引。</param>
    /// <param name="priority">目标优先级，空值表示取消选择。</param>
    /// <param name="cancellationToken">等待操作的取消令牌。</param>
    /// <returns>引擎处理及资料提交结果。</returns>
    public ValueTask<Result> SetFilePriorityAsync(PluginTaskId taskId, int fileIndex, TorrentFilePriority? priority, CancellationToken cancellationToken = default) =>
        ChangeAsync(taskId, nameof(SetFilePriorityAsync), cancellationToken, fileIndex, priority);

    /// <summary>
    /// 开始分享。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">等待操作的取消令牌。</param>
    /// <returns>引擎处理及资料提交结果。</returns>
    public ValueTask<Result> StartSeedingAsync(PluginTaskId taskId, CancellationToken cancellationToken = default) =>
        ChangeAsync(taskId, nameof(StartSeedingAsync), cancellationToken);

    /// <summary>
    /// 停止分享。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">等待操作的取消令牌。</param>
    /// <returns>引擎处理及资料提交结果。</returns>
    public ValueTask<Result> StopSeedingAsync(PluginTaskId taskId, CancellationToken cancellationToken = default) =>
        ChangeAsync(taskId, nameof(StopSeedingAsync), cancellationToken);

    /// <summary>
    /// 依次执行命令，只有引擎确认停止后才允许移除任务。
    /// </summary>
    /// <param name="id">原任务标识。</param>
    /// <param name="operation">入口方法名称。</param>
    /// <param name="token">等待执行的取消令牌。</param>
    /// <param name="index">文件索引。</param>
    /// <param name="priority">目标优先级。</param>
    /// <returns>命令执行结果。</returns>
    private async ValueTask<Result> ChangeAsync(PluginTaskId id, string operation, CancellationToken token,
        int index = -1, TorrentFilePriority? priority = null)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (id.PluginId != PluginId || _tasks.Find(t => t.Data.TaskId == id.TaskId) is not { } item)
                return Result.Failure("下载任务不存在。", errorCode: "torrents.task_not_found");
            var data = item.Data;
            var manager = item.Manager;
            if (_shutdown.IsCancellationRequested)
                return Result.Failure("下载插件正在停止。", errorCode: ErrorCodes.PluginDisabled);
            if (data.Intent == TorrentTaskIntent.Cancelled && operation != nameof(RemoveAsync))
                return Result.Failure("已取消的任务只能移除。", errorCode: "torrents.cancelled");
            _tasksChanged |= item.Accumulate();
            switch (operation)
            {
                case nameof(ResumeAsync):
                case nameof(StartSeedingAsync):
                    if (manager?.State is TorrentState.Downloading or TorrentState.Seeding)
                        return Result.Failure("任务已在运行。", errorCode: "torrents.running");
                    var torrent = await ReadTorrentAsync(item);
                    var previous = data.Intent;
                    data.Intent = operation == nameof(StartSeedingAsync) ? TorrentTaskIntent.Seed : TorrentTaskIntent.Download;
                    try
                    {
                        if (data.Intent == TorrentTaskIntent.Seed && manager?.State == TorrentState.Paused && !item.IsVerified)
                            throw new IOException("文件尚未通过校验。");
                        await StartTransferAsync(item, torrent, true);
                    }
                    catch
                    {
                        data.Intent = previous;
                        throw;
                    }
                    break;
                case nameof(PauseAsync):
                    if (manager != null)
                        await manager.PauseAsync();
                    data.Intent = TorrentTaskIntent.Paused;
                    break;
                case nameof(CancelAsync):
                case nameof(StopSeedingAsync):
                    if (operation == nameof(StopSeedingAsync) && !item.IsVerified)
                        return Result.Failure("尚未完成文件校验。", errorCode: "torrents.file_incomplete");
                    if (manager != null)
                        await manager.StopAsync();
                    data.Intent = operation == nameof(CancelAsync) ? TorrentTaskIntent.Cancelled : TorrentTaskIntent.Stopped;
                    break;
                case nameof(RemoveAsync):
                    return await RemoveTaskAsync(item);
                case nameof(SetFilePriorityAsync):
                    var source = await ReadTorrentAsync(item);
                    if ((uint)index >= source.Files.Count || priority.HasValue && !Enum.IsDefined(priority.Value))
                        return Result.Failure("文件或优先级无效。", errorCode: ErrorCodes.InvalidArgument);
                    var file = data.Files.Find(f => f.FileIndex == index);
                    if (priority == null && file != null && data.Files.Count == 1)
                        return Result.Failure("至少选择一个文件。", errorCode: ErrorCodes.InvalidArgument);
                    if (manager != null)
                        await manager.SetFilePriorityAsync(manager.Files[index], MapPriority(priority));
                    if (priority.HasValue)
                    {
                        if (file != null)
                            file.Priority = priority.Value;
                        else
                            data.Files.Add(new() { FileIndex = index, Priority = priority.Value });
                    }
                    else if (file != null)
                        data.Files.Remove(file);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(operation));
            }
            item.Accumulate();
            _tasksChanged = true;
            await SaveAsync(CancellationToken.None);
            return Result.Success();
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            SaveError = error.Message;
            return Result.Failure("任务处理或保存失败。", error, "torrents.operation_failed");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 停止任务并解除占用，清理插件资料失败时用仍保留该任务的内存列表恢复任务记录。
    /// </summary>
    /// <param name="item">用户选择移除的任务。</param>
    /// <returns>移除结果。</returns>
    private async Task<Result> RemoveTaskAsync(TorrentInfo item)
    {
        var infoHashes = (await ReadTorrentAsync(item)).InfoHashes;
        var engineSettings = _engine?.Settings ?? new EngineSettingsBuilder { CacheDirectory = PrepareFolder("engine") }.ToSettings();
        var resumePath = engineSettings.GetFastResumePath(infoHashes);
        var metadataPath = MetadataPath(item.Data.TaskId);
        if (item.Manager is { } manager)
        {
            await manager.StopAsync();
            if (!await GetEngine().RemoveAsync(manager, RemoveMode.KeepAllData))
                return Result.Failure("引擎未能解除任务占用。", errorCode: "torrents.remove_failed");
            item.Manager = null;
        }
        var remaining = new TorrentTasksData { Tasks = _tasks.Where(t => t != item).Select(t => t.Data).ToList() };
        var saved = await _storage.SaveAsync(TorrentTasksData.Purpose, remaining);
        if (!saved.IsSuccess)
            return saved;
        try
        {
            try
            {
                File.Delete(resumePath);
            }
            catch (DirectoryNotFoundException)
            {
                // 未运行过的暂停任务可能从未创建快速恢复目录。
            }
            File.Delete(metadataPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 列表仍含原任务。回写失败时保留待保存标记，交由后续保存或退出检查重试。
            _tasksChanged = true;
            await SaveAsync(CancellationToken.None);
            return Result.Failure("清理下载资料失败，已保留任务。", error, "torrents.operation_failed");
        }
        _tasks.Remove(item);
        _tasksChanged = false;
        if (SelectedTask == item.Data.TaskId)
            SelectedTask = null;
        return Result.Success();
    }

    #endregion
}
