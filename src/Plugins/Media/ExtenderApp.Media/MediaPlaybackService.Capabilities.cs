using System.IO;
using System.Windows;
using ExtenderApp.Contracts;
using ExtenderApp.FFmpegEngines;
using ExtenderApp.Media.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Media;

/// <summary>
/// 在播放页面所属线程执行已授权的业务命令。
/// </summary>
public sealed partial class MediaPlaybackService : Contracts.IMediaPlayer
{
    #region 打开和查询

    /// <summary>
    /// 核对本机路径和替换意图，激活页面后交由唯一的播放器打开。
    /// </summary>
    /// <param name="request">媒体路径、显示和播放意图。</param>
    /// <param name="cancellationToken">取消本次选片的令牌。</param>
    /// <returns>实际会话状态或打开失败原因。</returns>
    public async ValueTask<Result<MediaSessionInfo>> OpenAsync(OpenMediaRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || !Path.IsPathFullyQualified(request.Path) ||
            !Uri.TryCreate(request.Path, UriKind.Absolute, out var uri) || !uri.IsFile || uri.IsUnc ||
            !string.Equals(Path.GetFullPath(request.Path), uri.LocalPath, StringComparison.OrdinalIgnoreCase))
            return Result.Failure<MediaSessionInfo>("请选择本机完整文件路径。", errorCode: ErrorCodes.InvalidArgument);

        var caller = _context.CurrentCall?.CallerType;
        return await _dispatcher.InvokeAsync(async () =>
        {
            if (CurrentSession is { } previous && previous.Media.MediaUri != uri &&
                caller is CallerType.Assistant or CallerType.ExternalAgent &&
                MessageBox.Show($"是否允许助手替换当前视频并打开 {uri.LocalPath}？", "切换视频",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return Result.Failure<MediaSessionInfo>("已拒绝切换视频。", errorCode: ErrorCodes.PermissionDenied);

            if ((request.Show || request.Play) && !await _navigation.NavigateToPluginAsync(_context.PluginId))
                return Result.Failure<MediaSessionInfo>("无法激活视频页。", errorCode: "media.player.page_unavailable");

            try
            {
                await OpenAsync(uri, null, request.Play, cancellationToken);
                return Result.Success(Snapshot(CurrentSession!));
            }
            catch (IOException error)
            {
                return Result.Failure<MediaSessionInfo>("无法读取媒体或保存观看位置。", error, "media.player.io_error");
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return Result.Failure<MediaSessionInfo>("无法建立播放会话。", error, "media.player.open_failed");
            }
        }, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).Task.Unwrap();
    }

    /// <summary>
    /// 获取当前会话的只读状态。
    /// </summary>
    /// <param name="cancellationToken">取消本次查询的令牌。</param>
    /// <returns>无会话时成功返回空值。</returns>
    public async ValueTask<Result<MediaSessionInfo?>> GetStatusAsync(CancellationToken cancellationToken = default) =>
        await _dispatcher.InvokeAsync(() => Result.Success<MediaSessionInfo?>(CurrentSession is { } session ? Snapshot(session) : null),
            System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);

    /// <summary>
    /// 从同一播放器读取状态、实际位置与总时长。
    /// </summary>
    /// <param name="session">当前播放会话。</param>
    /// <returns>不含本机路径的会话信息。</returns>
    private MediaSessionInfo Snapshot(MediaPlaybackSession session)
    {
        var player = session.Player;
        var state = player.State switch
        {
            PlayerState.Playing => MediaPlaybackState.Playing,
            PlayerState.Completed => MediaPlaybackState.Ended,
            PlayerState.Buffering or PlayerState.Seeking => MediaPlaybackState.Loading,
            _ => MediaPlaybackState.Paused
        };
        return new(new(_context.PluginId, session.SessionId), state, player.Position, player.Info.Duration);
    }

    #endregion

    #region 会话控制

    /// <summary>
    /// 显示指定会话。
    /// </summary>
    /// <param name="sessionId">包含插件归属的会话标识。</param>
    /// <param name="cancellationToken">取消等待执行的令牌。</param>
    /// <returns>命令的执行结果。</returns>
    public ValueTask<Result> ShowAsync(PluginSessionId sessionId, CancellationToken cancellationToken = default) =>
        ControlAsync(sessionId, true, id => { return Task.CompletedTask; }, cancellationToken);

    /// <summary>
    /// 播放指定会话。
    /// </summary>
    /// <param name="sessionId">包含插件归属的会话标识。</param>
    /// <param name="cancellationToken">取消等待执行的令牌。</param>
    /// <returns>命令的执行结果。</returns>
    public ValueTask<Result> PlayAsync(PluginSessionId sessionId, CancellationToken cancellationToken = default) =>
        ControlAsync(sessionId, true, id => { Play(id); return Task.CompletedTask; }, cancellationToken);

    /// <summary>
    /// 暂停指定会话。
    /// </summary>
    /// <param name="sessionId">包含插件归属的会话标识。</param>
    /// <param name="cancellationToken">取消等待执行的令牌。</param>
    /// <returns>命令的执行结果。</returns>
    public ValueTask<Result> PauseAsync(PluginSessionId sessionId, CancellationToken cancellationToken = default) =>
        ControlAsync(sessionId, false, id => { Pause(id); return Task.CompletedTask; }, cancellationToken);

    /// <summary>
    /// 定位指定会话。
    /// </summary>
    /// <param name="sessionId">包含插件归属的会话标识。</param>
    /// <param name="positionMilliseconds">目标位置，单位为毫秒。</param>
    /// <param name="cancellationToken">取消等待执行的令牌。</param>
    /// <returns>命令的执行结果。</returns>
    public ValueTask<Result> SeekAsync(PluginSessionId sessionId, long positionMilliseconds, CancellationToken cancellationToken = default) =>
        ControlAsync(sessionId, false, id => { Seek(id, positionMilliseconds); return Task.CompletedTask; }, cancellationToken);

    /// <summary>
    /// 关闭指定会话。
    /// </summary>
    /// <param name="sessionId">包含插件归属的会话标识。</param>
    /// <param name="cancellationToken">取消等待执行的令牌。</param>
    /// <returns>命令的执行结果。</returns>
    public ValueTask<Result> CloseAsync(PluginSessionId sessionId, CancellationToken cancellationToken = default) =>
        ControlAsync(sessionId, false, CloseSessionAsync, cancellationToken);

    /// <summary>
    /// 在激活页面前后分别核验目标，拒绝迟到的会话命令。
    /// </summary>
    /// <param name="id">已授权的完整会话标识。</param>
    /// <param name="show">是否先激活页面。</param>
    /// <param name="execute">对当前会话执行的操作。</param>
    /// <param name="token">取消等待执行的令牌。</param>
    /// <returns>命令的执行结果。</returns>
    private async ValueTask<Result> ControlAsync(PluginSessionId id, bool show, Func<Guid, Task> execute, CancellationToken token) =>
        await _dispatcher.InvokeAsync(async () =>
        {
            if (id.PluginId != _context.PluginId || CurrentSession?.SessionId != id.SessionId)
                return Result.Failure("播放会话已结束。", errorCode: "media.player.session_ended");
            if (show && !await _navigation.NavigateToPluginAsync(_context.PluginId))
                return Result.Failure("无法激活视频页。", errorCode: "media.player.page_unavailable");
            token.ThrowIfCancellationRequested();
            if (CurrentSession?.SessionId != id.SessionId)
                return Result.Failure("播放会话已结束。", errorCode: "media.player.session_ended");
            await execute(id.SessionId);
            return Result.Success();
        }, System.Windows.Threading.DispatcherPriority.Normal, token).Task.Unwrap();

    #endregion
}
