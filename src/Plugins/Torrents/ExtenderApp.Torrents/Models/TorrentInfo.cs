using System.Diagnostics;
using System.IO;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Torrents.Contracts;
using MonoTorrent;
using MonoTorrent.Client;

namespace ExtenderApp.Torrents.Models;

/// <summary>
/// 关联任务参数与本次运行的引擎实例，重启时不自动连接。
/// </summary>
/// <param name="data">本任务唯一的持久化参数。</param>
internal sealed class TorrentInfo(TorrentTaskData data)
{
    /// <summary>
    /// 上一次已归入累计值的下载量。
    /// </summary>
    private long _downloaded;

    /// <summary>
    /// 上一次已归入累计值的上传量。
    /// </summary>
    private long _uploaded;

    /// <summary>
    /// 仅在实际做种期间运行的计时器。
    /// </summary>
    private readonly Stopwatch _seeding = new();

    /// <summary>
    /// 本次运行中已计入累计值的完整秒数。
    /// </summary>
    private long _seconds;

    /// <summary>
    /// 已处理的完成边沿，避免重新校验、退出无痕或清除历史后补记。
    /// </summary>
    internal HashSet<int> CompletedFiles { get; } = [];

    internal TorrentTaskData Data { get; } = data;
    internal TorrentManager? Manager { get; set; }
    internal string? Failure { get; set; }
    internal bool IsVerified => Manager is { HashChecked: true } manager &&
        Data.Files.All(file => manager.Files[file.FileIndex].BitField.AllTrue);

    /// <summary>
    /// 合并引擎新增的有效字节和实际做种秒数。
    /// </summary>
    /// <returns>累计值是否发生变化。</returns>
    internal bool Accumulate()
    {
        if (Manager is not { } manager)
            return false;
        var received = manager.Monitor.DataBytesReceived;
        var sent = manager.Monitor.DataBytesSent;
        if (manager.State == TorrentState.Seeding)
            _seeding.Start();
        else
            _seeding.Stop();
        long seconds = _seeding.ElapsedMilliseconds / 1000;
        bool changed = received != _downloaded || sent != _uploaded || seconds != _seconds;
        Data.TotalDownloadedBytes += received >= _downloaded ? received - _downloaded : received;
        Data.TotalUploadedBytes += sent >= _uploaded ? sent - _uploaded : sent;
        Data.TotalSeedingSeconds += seconds - _seconds;
        _downloaded = received;
        _uploaded = sent;
        _seconds = seconds;
        return changed;
    }

    /// <summary>
    /// 按任务策略判断选定文件完成后是否应停止分享。
    /// </summary>
    /// <returns>达到任一有效限制时返回真。</returns>
    internal bool ShouldStop() => Data.SeedingMode switch
    {
        TorrentSeedingMode.StopAfterDownload => Data.Intent != TorrentTaskIntent.Seed,
        TorrentSeedingMode.SeedUntilLimit =>
            Data.TotalSeedingSeconds >= Data.SeedingTimeLimitMinutes * 60L ||
            Data.TotalDownloadedBytes > 0 && (double)Data.TotalUploadedBytes / Data.TotalDownloadedBytes >= Data.SeedingRatioLimit,
        _ => false
    };

    /// <summary>
    /// 根据实际引擎和已保存的任务意图生成只读状态。
    /// </summary>
    /// <param name="pluginId">提供者标识。</param>
    /// <param name="includeFiles">是否包含逐个文件的明细。</param>
    /// <returns>包含文件校验状态与实时速率的任务信息。</returns>
    internal TorrentTaskInfo Snapshot(string pluginId, bool includeFiles)
    {
        var manager = Manager;
        var status = manager?.State switch
        {
            TorrentState.Error => PluginTaskStatus.Failed,
            _ when Failure != null => PluginTaskStatus.Failed,
            TorrentState.Stopping => PluginTaskStatus.Cancelling,
            TorrentState.Paused or TorrentState.HashingPaused => PluginTaskStatus.Paused,
            TorrentState.Starting => PluginTaskStatus.Pending,
            null or TorrentState.Stopped => Data.Intent switch
            {
                TorrentTaskIntent.Cancelled => PluginTaskStatus.Cancelled,
                TorrentTaskIntent.Stopped => PluginTaskStatus.Completed,
                _ => PluginTaskStatus.Paused
            },
            _ => PluginTaskStatus.Running
        };
        string[] actions = status switch
        {
            PluginTaskStatus.Running when manager?.State == TorrentState.Seeding => ["torrents.seed.stop", "torrents.pause"],
            PluginTaskStatus.Running => ["torrents.pause", "torrents.cancel", "torrents.priority"],
            PluginTaskStatus.Completed => ["torrents.seed.start", "torrents.remove"],
            PluginTaskStatus.Cancelled => ["torrents.remove"],
            PluginTaskStatus.Cancelling => [],
            _ => ["torrents.resume", "torrents.cancel", "torrents.remove"]
        };
        TorrentFileStatus[] files = [];
        if (includeFiles && manager != null)
        {
            files = new TorrentFileStatus[manager.Files.Count];
            for (int index = 0; index < files.Length; index++)
            {
                var file = manager.Files[index];
                TorrentFilePriority? priority = file.Priority switch
                {
                    Priority.DoNotDownload => null,
                    Priority.Low or Priority.Lowest => TorrentFilePriority.Low,
                    Priority.Normal => TorrentFilePriority.Normal,
                    Priority.High => TorrentFilePriority.High,
                    _ => TorrentFilePriority.Highest
                };
                files[index] = new(index, priority, file.BitField.PercentComplete,
                    manager.HashChecked && file.BitField.AllTrue);
            }
        }
        var title = manager?.Name ?? (Data.Source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)
            ? Data.InfoHash : Path.GetFileName(Data.Source));
        return new(new PluginTaskId(pluginId, Data.TaskId), title,
            status, manager?.PartialProgress, actions, Failure != null || manager?.Error != null ? "任务执行失败，请在下载页面检查。" : null,
            manager?.Monitor.DownloadRate ?? 0, manager?.Monitor.UploadRate ?? 0,
            manager?.State == TorrentState.Seeding, files);
    }
}
