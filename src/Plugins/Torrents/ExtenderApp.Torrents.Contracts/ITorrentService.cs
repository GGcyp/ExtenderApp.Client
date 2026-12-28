using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.Torrents.Contracts;

/// <summary>
/// 选中文件的引擎优先级。
/// </summary>
public enum TorrentFilePriority { Normal = 0, Low = 1, High = 2, Highest = 3 }

/// <summary>
/// 完成全部选定文件后的分享方式。
/// </summary>
public enum TorrentSeedingMode { StopAfterDownload = 0, SeedUntilLimit = 1, ContinuousSeeding = 2 }

/// <summary>
/// 下载插件对外返回的公共任务状态。
/// </summary>
public enum PluginTaskStatus { Pending, Running, Paused, Completed, Cancelling, Cancelled, Failed }

/// <summary>
/// 种子内的文件信息。
/// </summary>
/// <param name="FileIndex">从零开始的文件索引。</param>
/// <param name="Path">相对路径。</param>
/// <param name="Size">文件字节数。</param>
[BinaryObject]
public sealed record TorrentFileInfo(
    [property: BinaryMember(1)] int FileIndex,
    [property: BinaryMember(2)] string Path,
    [property: BinaryMember(3)] long Size)
{
    /// <summary>
    /// 供公共序列化库在按编号回填成员前构造记录。
    /// </summary>
    public TorrentFileInfo() : this(0, string.Empty, 0) { }
}

/// <summary>
/// 本地解析或显式联网取得的种子信息。
/// </summary>
/// <param name="InfoHash">种子摘要。</param>
/// <param name="Name">种子名称。</param>
/// <param name="Size">总字节数。</param>
/// <param name="Files">文件清单。</param>
[BinaryObject]
public sealed record TorrentMetadata(
    [property: BinaryMember(1)] string InfoHash,
    [property: BinaryMember(2)] string Name,
    [property: BinaryMember(3)] long Size,
    [property: BinaryMember(4)] TorrentFileInfo[] Files)
{
    /// <summary>
    /// 供公共序列化库在按编号回填成员前构造记录。
    /// </summary>
    public TorrentMetadata() : this(string.Empty, string.Empty, 0, []) { }
}

/// <summary>
/// 用户确认的下载请求。
/// </summary>
/// <param name="TaskId">提交前按目标预分配的完整任务标识。</param>
/// <param name="Source">本地种子完整路径或磁力链接。</param>
/// <param name="InfoHash">用户确认时的种子摘要。</param>
/// <param name="DownloadDirectory">用户确认的保存目录。</param>
/// <param name="Files">选中的文件索引及优先级。</param>
/// <param name="SeedingMode">完成后的分享策略。</param>
/// <param name="SeedingTimeLimitMinutes">做种时间上限，单位为分钟。</param>
/// <param name="SeedingRatioLimit">分享率上限。</param>
[BinaryObject]
public sealed record AddTorrentRequest(
    [property: BinaryMember(1)] PluginTaskId TaskId,
    [property: BinaryMember(2)] string Source,
    [property: BinaryMember(3)] string InfoHash,
    [property: BinaryMember(4)] string DownloadDirectory,
    [property: BinaryMember(5)] Dictionary<int, TorrentFilePriority> Files,
    [property: BinaryMember(6)] TorrentSeedingMode SeedingMode,
    [property: BinaryMember(7)] int? SeedingTimeLimitMinutes,
    [property: BinaryMember(8)] double? SeedingRatioLimit)
{
    /// <summary>
    /// 供公共序列化库在按编号回填成员前构造记录。
    /// </summary>
    public AddTorrentRequest() : this(default, string.Empty, string.Empty, string.Empty, [], default, null, null) { }
}

/// <summary>
/// 单个文件的运行状态。
/// </summary>
/// <param name="FileIndex">文件索引。</param>
/// <param name="Priority">未选中时为空。</param>
/// <param name="Progress">已完成百分比。</param>
/// <param name="Verified">是否已完成校验。</param>
[BinaryObject]
public sealed record TorrentFileStatus(
    [property: BinaryMember(1)] int FileIndex,
    [property: BinaryMember(2)] TorrentFilePriority? Priority,
    [property: BinaryMember(3)] double Progress,
    [property: BinaryMember(4)] bool Verified)
{
    /// <summary>
    /// 供公共序列化库在按编号回填成员前构造记录。
    /// </summary>
    public TorrentFileStatus() : this(0, null, 0, false) { }
}

/// <summary>
/// 下载任务的只读状态快照。
/// </summary>
/// <param name="TaskId">完整任务标识。</param>
/// <param name="Title">任务名称。</param>
/// <param name="Status">公共状态。</param>
/// <param name="Progress">选中文件的完成百分比。</param>
/// <param name="AvailableActions">允许请求的操作。</param>
/// <param name="Message">状态说明或失败信息。</param>
/// <param name="DownloadRate">每秒下载字节数。</param>
/// <param name="UploadRate">每秒上传字节数。</param>
/// <param name="IsSeeding">当前是否在做种。</param>
/// <param name="Files">文件状态。</param>
[BinaryObject]
public sealed record TorrentTaskInfo(
    [property: BinaryMember(1)] PluginTaskId TaskId,
    [property: BinaryMember(2)] string Title,
    [property: BinaryMember(3)] PluginTaskStatus Status,
    [property: BinaryMember(4)] double? Progress,
    [property: BinaryMember(5)] string[] AvailableActions,
    [property: BinaryMember(6)] string? Message,
    [property: BinaryMember(7)] long DownloadRate,
    [property: BinaryMember(8)] long UploadRate,
    [property: BinaryMember(9)] bool IsSeeding,
    [property: BinaryMember(10)] TorrentFileStatus[] Files)
{
    /// <summary>
    /// 供公共序列化库在按编号回填成员前构造记录。
    /// </summary>
    public TorrentTaskInfo() : this(default, string.Empty, default, null, [], null, 0, 0, false, []) { }
}

/// <summary>
/// 通过宿主授权执行下载和任务控制。
/// </summary>
[PluginContract("torrents.download", "1.0")]
public interface ITorrentService
{
    /// <summary>
    /// 在桌面显示本机种子预览，等待用户选择文件和保存目录。
    /// </summary>
    /// <param name="source">获准读取的本机种子完整路径。</param>
    /// <param name="cancellationToken">取消读取或显示的令牌。</param>
    /// <returns>预览显示结果，不表示受理任务。</returns>
    [PluginCapability("torrents.preview", PluginPermissions.FileRead)]
    ValueTask<Result> PreviewAsync(
        [PluginResource(PluginPermissions.FileRead, ResourceType.File)] string source,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 读取种子元数据。
    /// </summary>
    /// <param name="source">种子来源。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>读取种子元数据的结果。</returns>
    [PluginCapability("torrents.metadata", PluginPermissions.FileRead)]
    ValueTask<Result<TorrentMetadata>> GetMetadataAsync(
        [PluginResource(PluginPermissions.FileRead, ResourceType.File)] string source,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 受理已确认的下载任务。
    /// </summary>
    /// <param name="request">已选文件和任务参数。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>受理已确认的下载任务的结果。</returns>
    [PluginCapability("torrents.add", PluginPermissions.DownloadCreate, ExecutionMode = PluginExecutionMode.BackgroundTask)]
    ValueTask<Result<PluginTaskId>> AddAsync(
        [PluginResource(PluginPermissions.DownloadCreate, ResourceType.Task, nameof(AddTorrentRequest.TaskId))]
        [PluginResource(PluginPermissions.FileRead, ResourceType.File, nameof(AddTorrentRequest.Source))]
        [PluginResource(PluginPermissions.DownloadCreate, ResourceType.Directory, nameof(AddTorrentRequest.DownloadDirectory))] AddTorrentRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 查询任务列表。
    /// </summary>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>查询任务列表的结果。</returns>
    [PluginCapability("torrents.list", "torrents.list")]
    ValueTask<Result<TorrentTaskInfo[]>> GetTasksAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 查询任务状态。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>查询任务状态的结果。</returns>
    [PluginCapability("torrents.status", "torrents.status")]
    ValueTask<Result<TorrentTaskInfo>> GetStatusAsync(
        [PluginResource("torrents.status", ResourceType.Task)] PluginTaskId taskId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 暂停任务。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>暂停任务的结果。</returns>
    [PluginCapability("torrents.pause", "torrents.pause")]
    ValueTask<Result> PauseAsync(
        [PluginResource("torrents.pause", ResourceType.Task)] PluginTaskId taskId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 继续任务。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>继续任务的结果。</returns>
    [PluginCapability("torrents.resume", "torrents.resume")]
    ValueTask<Result> ResumeAsync(
        [PluginResource("torrents.resume", ResourceType.Task)] PluginTaskId taskId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 取消任务并保留文件。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>取消任务并保留文件的结果。</returns>
    [PluginCapability("torrents.cancel", "torrents.cancel")]
    ValueTask<Result> CancelAsync(
        [PluginResource("torrents.cancel", ResourceType.Task)] PluginTaskId taskId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 移除任务并保留文件。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>移除任务并保留文件的结果。</returns>
    [PluginCapability("torrents.remove", "torrents.remove")]
    ValueTask<Result> RemoveAsync(
        [PluginResource("torrents.remove", ResourceType.Task)] PluginTaskId taskId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 调整文件选择及优先级。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="fileIndex">文件索引。</param>
    /// <param name="priority">优先级，空值表示取消选择。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>调整文件选择及优先级的结果。</returns>
    [PluginCapability("torrents.priority", "torrents.priority")]
    ValueTask<Result> SetFilePriorityAsync(
        [PluginResource("torrents.priority", ResourceType.Task)] PluginTaskId taskId,
        int fileIndex,
        TorrentFilePriority? priority,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 开始分享。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>开始分享的结果。</returns>
    [PluginCapability("torrents.seed.start", "torrents.seed.start")]
    ValueTask<Result> StartSeedingAsync(
        [PluginResource("torrents.seed.start", ResourceType.Task)] PluginTaskId taskId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 停止分享。
    /// </summary>
    /// <param name="taskId">原任务标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>停止分享的结果。</returns>
    [PluginCapability("torrents.seed.stop", "torrents.seed.stop")]
    ValueTask<Result> StopSeedingAsync(
        [PluginResource("torrents.seed.stop", ResourceType.Task)] PluginTaskId taskId,
        CancellationToken cancellationToken = default);
}
