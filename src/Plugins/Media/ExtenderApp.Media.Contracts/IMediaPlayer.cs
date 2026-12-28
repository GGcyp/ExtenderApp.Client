using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.Media.Contracts;

/// <summary>
/// 本机媒体打开请求。
/// </summary>
/// <param name="Path">获准读取的完整文件路径。</param>
/// <param name="Show">是否显示视频页。</param>
/// <param name="Play">是否明确要求开始播放。</param>
[BinaryObject]
public sealed record OpenMediaRequest(
    [property: BinaryMember(1, IsRequired = true)] string Path,
    [property: BinaryMember(2)] bool Show,
    [property: BinaryMember(3)] bool Play)
{
    /// <summary>
    /// 供公共序列化库在按编号回填成员前构造记录。
    /// </summary>
    public OpenMediaRequest() : this(string.Empty, false, false) { }
}

/// <summary>
/// 播放会话的公开状态。
/// </summary>
public enum MediaPlaybackState
{
    Loading,
    Playing,
    Paused,
    Ended,
    Failed
}

/// <summary>
/// 不包含文件路径的播放会话快照。
/// </summary>
/// <param name="SessionId">包含提供者的会话标识。</param>
/// <param name="State">当前播放状态。</param>
/// <param name="PositionMilliseconds">实际播放位置，单位为毫秒。</param>
/// <param name="DurationMilliseconds">媒体总时长，单位为毫秒。</param>
[BinaryObject]
public sealed record MediaSessionInfo(
    [property: BinaryMember(1)] PluginSessionId SessionId,
    [property: BinaryMember(2)] MediaPlaybackState State,
    [property: BinaryMember(3)] long PositionMilliseconds,
    [property: BinaryMember(4)] long DurationMilliseconds)
{
    /// <summary>
    /// 供公共序列化库在按编号回填成员前构造记录。
    /// </summary>
    public MediaSessionInfo() : this(default, default, 0, 0) { }
}

/// <summary>
/// 通过宿主逐次授权的内置播放器操作。
/// </summary>
[PluginContract("media.player", "1.0")]
public interface IMediaPlayer
{
    /// <summary>
    /// 打开或复用媒体会话。
    /// </summary>
    /// <param name="request">路径和播放意图。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>打开或复用媒体会话的结果。</returns>
    [PluginCapability("media.open", PluginPermissions.MediaPlay)]
    ValueTask<Result<MediaSessionInfo>> OpenAsync(
        [PluginResource(PluginPermissions.FileRead, ResourceType.File, nameof(OpenMediaRequest.Path))] OpenMediaRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 查询播放状态，无会话时返回空值。
    /// </summary>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>查询播放状态，无会话时返回空值的结果。</returns>
    [PluginCapability("media.status", PluginPermissions.MediaStatus)]
    ValueTask<Result<MediaSessionInfo?>> GetStatusAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 显示指定会话。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>显示指定会话的结果。</returns>
    [PluginCapability("media.show", "media.show")]
    ValueTask<Result> ShowAsync(
        [PluginResource("media.show", ResourceType.Session)] PluginSessionId sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 播放指定会话。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>播放指定会话的结果。</returns>
    [PluginCapability("media.play", "media.play")]
    ValueTask<Result> PlayAsync(
        [PluginResource("media.play", ResourceType.Session)] PluginSessionId sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 暂停指定会话。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>暂停指定会话的结果。</returns>
    [PluginCapability("media.pause", "media.pause")]
    ValueTask<Result> PauseAsync(
        [PluginResource("media.pause", ResourceType.Session)] PluginSessionId sessionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 定位指定会话。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    /// <param name="positionMilliseconds">目标位置，单位为毫秒。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>定位指定会话的结果。</returns>
    [PluginCapability("media.seek", "media.seek")]
    ValueTask<Result> SeekAsync(
        [PluginResource("media.seek", ResourceType.Session)] PluginSessionId sessionId,
        long positionMilliseconds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 关闭指定会话。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    /// <param name="cancellationToken">取消本次请求的令牌。</param>
    /// <returns>关闭指定会话的结果。</returns>
    [PluginCapability("media.close", "media.close")]
    ValueTask<Result> CloseAsync(
        [PluginResource("media.close", ResourceType.Session)] PluginSessionId sessionId,
        CancellationToken cancellationToken = default);
}
