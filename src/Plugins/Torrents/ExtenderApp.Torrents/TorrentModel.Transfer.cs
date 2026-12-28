using System.IO;
using ExtenderApp.Contracts;
using ExtenderApp.Media.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Torrents.Contracts;
using ExtenderApp.Torrents.Models;
using MonoTorrent;
using MonoTorrent.Client;

namespace ExtenderApp.Torrents;

/// <summary>
/// 在已确认的目录内管理选定文件、恢复与实际引擎状态。
/// </summary>
internal sealed partial class TorrentModel
{
    #region 写入范围与启动

    /// <summary>
    /// 审查写入目标、同名冲突和剩余空间。
    /// </summary>
    /// <param name="torrent">经确认的元数据。</param>
    /// <param name="data">用户选择的目录和选定文件。</param>
    /// <param name="resume">是否复核此任务原有文件。</param>
    private static void ValidatePaths(Torrent torrent, TorrentTaskData data, bool resume)
    {
        string root = data.DownloadDirectory;
        if (new Uri(root).IsUnc || !Directory.Exists(root) || new DriveInfo(root).DriveType == DriveType.Network)
            throw new IOException("请选择可用的本机保存目录。");
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long remaining = 0;
        if (data.Files.Any(f => (uint)f.FileIndex >= torrent.Files.Count))
            throw new InvalidDataException("文件选择与种子不符。");
        for (int index = 0; index < torrent.Files.Count; index++)
        {
            var file = torrent.Files[index];
            var path = Path.GetFullPath(file.Path, root);
            CheckTarget(root, path, resume);
            if (!targets.Add(path))
                throw new IOException("种子中包含重复文件路径。");
            if (data.Files.Exists(f => f.FileIndex == index))
                remaining = checked(remaining + Math.Max(0, file.Length - (File.Exists(path) ? new FileInfo(path).Length : 0)));
        }
        if (new DriveInfo(root).AvailableFreeSpace < remaining)
            throw new IOException("保存目录可用空间不足。");
    }

    /// <summary>
    /// 核对规范化后的实际路径和祖先目录，拒绝越界、重解析点与未知归属的既有文件。
    /// </summary>
    /// <param name="root">已授权目录。</param>
    /// <param name="path">预期写入或交接的完整路径。</param>
    /// <param name="resume">是否为原任务复核已下载的文件。</param>
    private static void CheckTarget(string root, string path, bool resume)
    {
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative == "." || relative == ".." || relative.StartsWith("..\\", StringComparison.Ordinal) ||
            relative.Contains(':') || Directory.Exists(path) || !resume && File.Exists(path))
            throw new IOException("写入目标越界或已存在，请选择独立目录。");
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("保存路径包含重解析点。");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    /// <summary>
    /// 将对外优先级映射到引擎，未选择的文件不下载。
    /// </summary>
    /// <param name="priority">已确认的文件优先级。</param>
    /// <returns>引擎文件优先级。</returns>
    private static Priority MapPriority(TorrentFilePriority? priority) => priority switch
    {
        null => Priority.DoNotDownload,
        TorrentFilePriority.Normal => Priority.Normal,
        TorrentFilePriority.Low => Priority.Low,
        TorrentFilePriority.High => Priority.High,
        TorrentFilePriority.Highest => Priority.Highest,
        _ => throw new ArgumentOutOfRangeException(nameof(priority))
    };

    /// <summary>
    /// 在启动网络传输前等待全部选择生效，恢复时重新检查本地分片。
    /// </summary>
    /// <param name="item">目标任务。</param>
    /// <param name="torrent">已核验摘要的标准种子。</param>
    /// <param name="resume">是否恢复原任务。</param>
    /// <returns>引擎启动任务。</returns>
    private async Task StartTransferAsync(TorrentInfo item, Torrent torrent, bool resume)
    {
        await PrepareTransferAsync(item, torrent, resume);
        await item.Manager!.StartAsync();
        item.Failure = null;
        _monitor ??= MonitorAsync(_shutdown.Token);
    }

    /// <summary>
    /// 绑定本机目标并按种子重新校验，不自动开始传输。
    /// </summary>
    /// <param name="item">正在核验的任务。</param>
    /// <param name="torrent">已核对身份的元数据。</param>
    /// <param name="resume">是否复核已有分片。</param>
    /// <returns>本机校验任务。</returns>
    private async Task PrepareTransferAsync(TorrentInfo item, Torrent torrent, bool resume)
    {
        var data = item.Data;
        if (resume)
            ValidatePaths(torrent, data, true);
        if (item.Manager == null)
        {
            var manager = await GetEngine().AddAsync(torrent, data.DownloadDirectory);
            try
            {
                for (int index = 0; index < manager.Files.Count; index++)
                {
                    var file = manager.Files[index];
                    CheckTarget(data.DownloadDirectory, file.FullPath, resume);
                    var choice = data.Files.Find(f => f.FileIndex == index);
                    await manager.SetFilePriorityAsync(file, MapPriority(choice?.Priority));
                }
                foreach (var tracker in data.ExtraTrackers)
                    await manager.TrackerManager.AddTrackerAsync(new Uri(tracker));
                item.Manager = manager;
            }
            catch
            {
                await GetEngine().RemoveAsync(manager);
                throw;
            }
        }
        if (resume && item.Manager.State == TorrentState.Stopped)
        {
            await item.Manager.HashCheckAsync(false);
            if (!item.Manager.HashChecked)
                throw new IOException("未能确认本地文件校验结果。");
            foreach (var file in data.Files)
                if (item.Manager.Files[file.FileIndex].BitField.AllTrue)
                    item.CompletedFiles.Add(file.FileIndex);
            if (data.Intent == TorrentTaskIntent.Seed && !item.IsVerified)
                throw new IOException("所选文件尚未通过完整校验，不能开始分享。");
        }
    }

    /// <summary>
    /// 在用户明确选定的目录复核已恢复任务，校验和保存成功后才采用新路径。
    /// </summary>
    /// <param name="id">原任务标识。</param>
    /// <param name="directory">本机重新定位的下载根目录。</param>
    /// <returns>重新定位结果，成功后仍保持停止状态。</returns>
    internal async Task<Result> RelocateAsync(Guid id, string directory)
    {
        await _gate.WaitAsync();
        try
        {
            var item = _tasks.Find(t => t.Data.TaskId == id);
            if (item == null || item.Manager is { State: not (TorrentState.Stopped or TorrentState.Paused) })
                return Result.Failure("请先暂停需要定位的任务。", errorCode: "torrents.not_paused");
            var torrent = await ReadTorrentAsync(item);
            var data = item.Data;
            directory = Path.GetFullPath(directory);
            var candidate = new TorrentInfo(data with { DownloadDirectory = directory });
            ValidatePaths(torrent, candidate.Data, true);
            if (item.Manager is { } old)
            {
                item.Accumulate();
                await old.StopAsync();
                item.Accumulate();
                if (!await GetEngine().RemoveAsync(old, RemoveMode.KeepAllData))
                    return Result.Failure("无法解除原目录占用。", errorCode: "torrents.remove_failed");
                item.Manager = null;
                _tasksChanged = true;
            }
            candidate.Data.TotalDownloadedBytes = data.TotalDownloadedBytes;
            candidate.Data.TotalUploadedBytes = data.TotalUploadedBytes;
            candidate.Data.TotalSeedingSeconds = data.TotalSeedingSeconds;
            try
            {
                await PrepareTransferAsync(candidate, torrent, true);
                var manager = candidate.Manager!;
                if (data.Files.Any(f => File.Exists(manager.Files[f.FileIndex].FullPath) &&
                    manager.Files[f.FileIndex].Length > 0 && manager.Files[f.FileIndex].BitField.AllFalse) ||
                    !data.Files.Any(f => manager.Files[f.FileIndex].BitField.TrueCount > 0) ||
                    data.Intent == TorrentTaskIntent.Stopped && !candidate.IsVerified)
                    return Result.Failure("新目录缺少已验证的原任务文件或分片。", errorCode: "torrents.files_mismatch");

                var snapshot = new TorrentTasksData
                {
                    Tasks = _tasks.Select(t => t == item ? candidate.Data : t.Data).ToList()
                };
                var saved = await _storage.SaveAsync(TorrentTasksData.Purpose, snapshot);
                if (!saved.IsSuccess)
                    return saved;
                _tasks[_tasks.IndexOf(item)] = candidate;
                _tasksChanged = false;
                return Result.Success("已重新定位并校验，未启动传输。");
            }
            finally
            {
                if (candidate.Manager is { } pending && !_tasks.Contains(candidate))
                {
                    await pending.StopAsync();
                    await GetEngine().RemoveAsync(pending, RemoveMode.KeepAllData);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 检查选中文件校验结果、统计增量和分享限制，低频合并写入。
    /// </summary>
    /// <param name="token">插件停止令牌。</param>
    /// <returns>直到插件停止才完成的监视任务。</returns>
    private async Task MonitorAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        int ticks = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                await _gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    bool commit = ++ticks % 30 == 0;
                    foreach (var item in _tasks)
                    {
                        if (item.Manager is not { State: TorrentState.Downloading or TorrentState.Seeding } manager)
                            continue;
                        _tasksChanged |= item.Accumulate();
                        if (!manager.HashChecked)
                            continue;
                        CheckCompletedFiles(item);
                        if (!item.IsVerified || !item.ShouldStop())
                            continue;
                        await manager.StopAsync();
                        item.Accumulate();
                        item.Data.Intent = TorrentTaskIntent.Stopped;
                        _tasksChanged = true;
                        commit = true;
                    }
                    if (commit)
                        await SaveAsync(token);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    SaveError = error.Message;
                }
                finally
                {
                    _gate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    #endregion

    #region 文件交接

    /// <summary>
    /// 获取本机任务的保存目录。
    /// </summary>
    /// <param name="id">所选任务标识。</param>
    /// <returns>保存目录的完整路径。</returns>
    internal async Task<string> GetDirectoryAsync(Guid id)
    {
        await _gate.WaitAsync();
        try
        {
            return _tasks.First(t => t.Data.TaskId == id).Data.DownloadDirectory;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 获取已选择任务的本机文件清单，不启动下载。
    /// </summary>
    /// <param name="id">目标任务。</param>
    /// <returns>种子文件清单。</returns>
    internal async Task<TorrentMetadata> GetFilesAsync(Guid id)
    {
        await _gate.WaitAsync();
        try
        {
            var item = _tasks.First(t => t.Data.TaskId == id);
            return Describe(await ReadTorrentAsync(item));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 补齐缺失的标准种子文件。只接收与原任务摘要一致、包含所有已选索引的本机种子。
    /// </summary>
    /// <param name="id">恢复任务的标识。</param>
    /// <param name="source">用户重新提供的本机种子文件。</param>
    /// <returns>元数据补齐结果。</returns>
    internal async Task<Result> RestoreMetadataAsync(Guid id, string source)
    {
        if (!Path.IsPathFullyQualified(source) || new Uri(source).IsUnc)
            return Result.Failure("请选择本机种子。", errorCode: ErrorCodes.InvalidArgument);
        var bytes = await File.ReadAllBytesAsync(source);
        var torrent = await Torrent.LoadAsync(bytes.AsMemory());
        await _gate.WaitAsync();
        try
        {
            var item = _tasks.Find(t => t.Data.TaskId == id);
            if (item == null || !string.Equals(torrent.InfoHashes.V1OrV2.ToHex(), item.Data.InfoHash,
                StringComparison.OrdinalIgnoreCase) || item.Data.Files.Any(f => (uint)f.FileIndex >= torrent.Files.Count))
                return Result.Failure("提供的种子与原任务不符。", errorCode: "torrents.metadata_mismatch");
            PrepareFolder("metadata");
            var target = MetadataPath(id);
            if (File.Exists(target))
                return Result.Failure("任务已有标准种子，未覆盖原件。", errorCode: "torrents.metadata_exists");
            await SaveMetadataAsync(target, bytes, CancellationToken.None);
            return Result.Success();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 将已确认的标准种子独占写入新文件，写入失败只清理本次创建的文件。
    /// </summary>
    /// <param name="path">任务对应的标准种子路径。</param>
    /// <param name="bytes">已验证的种子内容。</param>
    /// <param name="token">写入取消令牌。</param>
    /// <returns>持久写入任务。</returns>
    private static async Task SaveMetadataAsync(string path, byte[] bytes, CancellationToken token)
    {
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
        try
        {
            await using (stream)
            {
                await stream.WriteAsync(bytes, token);
                stream.Flush(true);
            }
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    /// <summary>
    /// 恢复或查看任务时复核原种子身份。
    /// </summary>
    /// <param name="item">已受理的原任务。</param>
    /// <returns>已经核对的标准种子。</returns>
    private async Task<Torrent> ReadTorrentAsync(TorrentInfo item)
    {
        var torrent = item.Manager?.Torrent ?? await Torrent.LoadAsync(MetadataPath(item.Data.TaskId));
        if (!string.Equals(torrent.InfoHashes.V1OrV2.ToHex(), item.Data.InfoHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("任务元数据与原种子不匹配。");
        return torrent;
    }

    /// <summary>
    /// 只交接单个已选、校验完成且可读的文件，释放任务锁后再请求播放器。
    /// </summary>
    /// <param name="id">任务标识。</param>
    /// <param name="index">文件索引。</param>
    /// <returns>播放器返回的实际会话或失败原因。</returns>
    internal async Task<Result<MediaSessionInfo>> OpenVideoAsync(Guid id, int index)
    {
        string path;
        await _gate.WaitAsync();
        try
        {
            var item = _tasks.Find(t => t.Data.TaskId == id);
            if (item is { Manager: null } && item.Data.Files.Exists(f => f.FileIndex == index))
                await PrepareTransferAsync(item, await ReadTorrentAsync(item), true);
            if (item?.Manager is not { HashChecked: true } manager || !item.Data.Files.Exists(f => f.FileIndex == index) ||
                !manager.Files[index].BitField.AllTrue)
                return Result.Failure<MediaSessionInfo>("请先完成所选文件的校验。", errorCode: "torrents.file_incomplete");
            var file = manager.Files[index];
            path = file.FullPath;
            CheckTarget(item.Data.DownloadDirectory, path, true);
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length != file.Length)
                return Result.Failure<MediaSessionInfo>("文件已变化，请重新校验。", errorCode: "torrents.file_changed");
        }
        finally
        {
            _gate.Release();
        }
        return await _context.Capabilities.Get<IMediaPlayer>().OpenAsync(new(path, true, true));
    }

    #endregion
}
