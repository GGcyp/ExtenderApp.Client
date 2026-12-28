using System.IO;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.Media.Models;

/// <summary>
/// 播放偏好与观看记录保留设置。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed record MediaSettingsData : IDataRoot
{
    public static string Purpose => "settings";

    [BinaryMember(1)]
    public float Volume { get; set; } = 0.5f;

    [BinaryMember(2)]
    public double SpeedRatio { get; set; } = 1;

    [BinaryMember(3)]
    public bool HistoryEnabled { get; set; } = true;

    [BinaryMember(4)]
    public int? HistoryRetentionDays { get; set; } = 90;

    /// <summary>
    /// 检查音量、倍速和保留期限。
    /// </summary>
    /// <returns>可直接用于本机播放时返回真。</returns>
    public bool IsValidForStorage() =>
        Volume is >= 0 and <= 1 && SpeedRatio is >= 0.5 and <= 3 &&
        HistoryRetentionDays is null or > 0;
}

/// <summary>
/// 播放插件独立维护的观看历史。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class MediaHistoryData : IDataRoot
{
    public static string Purpose => "history";

    [BinaryMember(1, IsRequired = true)]
    public List<MediaHistoryEntryData> Entries { get; set; } = [];

    /// <summary>
    /// 验证文件身份、进度与观看记录唯一性。
    /// </summary>
    /// <returns>全部条目可用且没有重复时返回真。</returns>
    public bool IsValidForStorage()
    {
        var ids = new HashSet<Guid>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return Entries != null && Entries.All(entry => entry != null &&
            entry.RecordId != Guid.Empty && ids.Add(entry.RecordId) && !string.IsNullOrEmpty(entry.FilePath) &&
            Path.IsPathFullyQualified(entry.FilePath) && paths.Add(entry.FilePath) &&
            entry.LastWriteTimeUtc != default && entry.LastWatchedTimeUtc != default && entry.FileLength >= 0 &&
            entry.PositionMilliseconds >= 0 && (!entry.IsCompleted || entry.PositionMilliseconds == 0));
    }
}

/// <summary>
/// 保存文件身份和已生效的观看位置。
/// </summary>
[BinaryObject]
internal sealed record MediaHistoryEntryData
{
    [BinaryMember(1, IsRequired = true)]
    public Guid RecordId { get; set; }

    [BinaryMember(2, IsRequired = true)]
    public string FilePath { get; set; } = null!;

    [BinaryMember(3, IsRequired = true)]
    public long FileLength { get; set; }

    [BinaryMember(4, IsRequired = true)]
    public DateTimeOffset LastWriteTimeUtc { get; set; }

    [BinaryMember(5, IsRequired = true)]
    public DateTimeOffset LastWatchedTimeUtc { get; set; }

    [BinaryMember(6)]
    public long PositionMilliseconds { get; set; }

    [BinaryMember(7)]
    public bool IsCompleted { get; set; }
}
