using System.IO;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;
using ExtenderApp.Torrents.Contracts;

namespace ExtenderApp.Torrents.Models;

/// <summary>
/// 重启后按暂停恢复的任务意图。
/// </summary>
internal enum TorrentTaskIntent { Paused = 0, Download = 1, Seed = 2, Cancelled = 3, Stopped = 4 }

/// <summary>
/// BT 全局限速、默认参数及记录策略。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed record TorrentSettingsData : IDataRoot
{
    public static string Purpose => "settings";

    [BinaryMember(1)]
    public string? DefaultDownloadDirectory { get; set; }

    [BinaryMember(2)]
    public int MaximumDownloadRate { get; set; }

    [BinaryMember(3)]
    public int MaximumUploadRate { get; set; }

    [BinaryMember(4)]
    public TorrentSeedingMode SeedingMode { get; set; }

    [BinaryMember(5)]
    public int? SeedingTimeLimitMinutes { get; set; }

    [BinaryMember(6)]
    public double? SeedingRatioLimit { get; set; }

    [BinaryMember(7)]
    public bool ExtraTrackersEnabled { get; set; }

    [BinaryMember(8)]
    public List<string> ExtraTrackers { get; set; } = [];

    [BinaryMember(9)]
    public bool HistoryEnabled { get; set; } = true;

    [BinaryMember(10)]
    public int? HistoryRetentionDays { get; set; }

    /// <summary>
    /// 启动、备份与设置提交共用的参数校验，不要求原设备的下载目录仍在线。
    /// </summary>
    /// <returns>设置是否有效。</returns>
    public bool IsValidForStorage() =>
        MaximumDownloadRate >= 0 && MaximumUploadRate >= 0 &&
        (DefaultDownloadDirectory == null || Path.IsPathFullyQualified(DefaultDownloadDirectory)) &&
        HistoryRetentionDays is null or > 0 &&
        IsValidSeeding(SeedingMode, SeedingTimeLimitMinutes, SeedingRatioLimit) &&
        IsValidTrackers(ExtraTrackers);

    /// <summary>
    /// 校验附加来源协议和地址，普通资料不保存内嵌账户密码。
    /// </summary>
    /// <param name="trackers">附加来源地址。</param>
    /// <returns>是否全部为支持的来源。</returns>
    internal static bool IsValidTrackers(List<string> trackers) =>
        trackers != null && trackers.All(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" or "udp" && uri.UserInfo.Length == 0 && uri.Host.Length > 0);

    /// <summary>
    /// 校验分享策略与限制的一致性。
    /// </summary>
    /// <param name="mode">做种策略。</param>
    /// <param name="minutes">分钟上限。</param>
    /// <param name="ratio">分享率上限。</param>
    /// <returns>限额做种至少存在一个正数限制时才允许使用。</returns>
    internal static bool IsValidSeeding(TorrentSeedingMode mode, int? minutes, double? ratio) =>
        Enum.IsDefined(mode) && (minutes == null || minutes > 0) &&
        (ratio == null || double.IsFinite(ratio.Value) && ratio > 0) &&
        (mode != TorrentSeedingMode.SeedUntilLimit || minutes != null || ratio != null);
}

/// <summary>
/// 可恢复的任务描述。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class TorrentTasksData : IDataRoot
{
    public static string Purpose => "tasks";

    [BinaryMember(1, IsRequired = true)]
    public List<TorrentTaskData> Tasks { get; set; } = [];

    /// <summary>
    /// 核对任务身份、去重摘要、选定文件和累计计数，启动与备份恢复使用相同规则。
    /// </summary>
    /// <returns>全部任务均有效且无身份冲突时返回真。</returns>
    public bool IsValidForStorage()
    {
        if (Tasks == null)
            return false;
        var ids = new HashSet<Guid>();
        var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in Tasks)
        {
            if (task == null || task.TaskId == Guid.Empty || !ids.Add(task.TaskId) ||
                task.InfoHash is not { Length: 40 or 64 } || !task.InfoHash.All(Uri.IsHexDigit) || !hashes.Add(task.InfoHash) ||
                string.IsNullOrWhiteSpace(task.Source) || task.CreatedTimeUtc == default ||
                string.IsNullOrWhiteSpace(task.DownloadDirectory) || !Path.IsPathFullyQualified(task.DownloadDirectory) ||
                !Enum.IsDefined(task.Intent) || task.Files is not { Count: > 0 } ||
                !TorrentSettingsData.IsValidSeeding(task.SeedingMode, task.SeedingTimeLimitMinutes, task.SeedingRatioLimit) ||
                !TorrentSettingsData.IsValidTrackers(task.ExtraTrackers) ||
                task.TotalDownloadedBytes < 0 || task.TotalUploadedBytes < 0 || task.TotalSeedingSeconds < 0)
                return false;
            var indices = new HashSet<int>();
            foreach (var file in task.Files)
                if (file == null || file.FileIndex < 0 || !indices.Add(file.FileIndex) || !Enum.IsDefined(file.Priority))
                    return false;
        }
        return true;
    }
}

/// <summary>
/// 按种子摘要去重的任务参数和累计值。
/// </summary>
[BinaryObject]
internal sealed record TorrentTaskData
{
    [BinaryMember(1, IsRequired = true)]
    public Guid TaskId { get; set; }

    [BinaryMember(2, IsRequired = true)]
    public string InfoHash { get; set; } = null!;

    [BinaryMember(3, IsRequired = true)]
    public string Source { get; set; } = null!;

    [BinaryMember(4, IsRequired = true)]
    public string DownloadDirectory { get; set; } = null!;

    [BinaryMember(5, IsRequired = true)]
    public DateTimeOffset CreatedTimeUtc { get; set; }

    [BinaryMember(6)]
    public TorrentTaskIntent Intent { get; set; }

    [BinaryMember(7, IsRequired = true)]
    public List<TorrentTaskFileData> Files { get; set; } = [];

    [BinaryMember(8)]
    public TorrentSeedingMode SeedingMode { get; set; }

    [BinaryMember(9)]
    public int? SeedingTimeLimitMinutes { get; set; }

    [BinaryMember(10)]
    public double? SeedingRatioLimit { get; set; }

    [BinaryMember(11)]
    public List<string> ExtraTrackers { get; set; } = [];

    [BinaryMember(12)]
    public long TotalDownloadedBytes { get; set; }

    [BinaryMember(13)]
    public long TotalUploadedBytes { get; set; }

    [BinaryMember(14)]
    public long TotalSeedingSeconds { get; set; }
}

/// <summary>
/// 选中文件的索引与优先级。
/// </summary>
[BinaryObject]
internal sealed class TorrentTaskFileData
{
    [BinaryMember(1, IsRequired = true)]
    public int FileIndex { get; set; }

    [BinaryMember(2)]
    public TorrentFilePriority Priority { get; set; }
}

/// <summary>
/// 独立于任务恢复的下载完成历史。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class TorrentHistoryData : IDataRoot
{
    public static string Purpose => "history";

    [BinaryMember(1, IsRequired = true)]
    public List<TorrentHistoryEntryData> Entries { get; set; } = [];

    /// <summary>
    /// 核对独立下载历史的记录身份与任务文件组合。
    /// </summary>
    /// <returns>所有记录有效且未重复时返回真。</returns>
    public bool IsValidForStorage()
    {
        var ids = new HashSet<Guid>();
        var files = new HashSet<(Guid, int)>();
        return Entries != null && Entries.All(e => e != null && e.RecordId != Guid.Empty &&
            ids.Add(e.RecordId) && e.TaskId != Guid.Empty && e.FileIndex >= 0 && files.Add((e.TaskId, e.FileIndex)) &&
            !string.IsNullOrWhiteSpace(e.FilePath) && Path.IsPathFullyQualified(e.FilePath) &&
            e.FileLength >= 0 && e.CompletedTimeUtc != default);
    }
}

/// <summary>
/// 已校验完成的选中文件记录。
/// </summary>
[BinaryObject]
internal sealed class TorrentHistoryEntryData
{
    [BinaryMember(1, IsRequired = true)]
    public Guid RecordId { get; set; }

    [BinaryMember(2, IsRequired = true)]
    public Guid TaskId { get; set; }

    [BinaryMember(3, IsRequired = true)]
    public int FileIndex { get; set; }

    [BinaryMember(4, IsRequired = true)]
    public string FilePath { get; set; } = null!;

    [BinaryMember(5, IsRequired = true)]
    public long FileLength { get; set; }

    [BinaryMember(6, IsRequired = true)]
    public DateTimeOffset CompletedTimeUtc { get; set; }
}
