using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ExtenderApp.Abstract;
using ExtenderApp.History.Contracts;
using ExtenderApp.FFmpegEngines;
using ExtenderApp.FFmpegEngines.Medias;
using ExtenderApp.Media.Models;
using ExtenderApp.Plugin.Contracts;
using NAudio;

namespace ExtenderApp.Media;

/// <summary>
/// 在一次插件运行中管理唯一的播放会话、音视频输出和播放列表。
/// </summary>
public sealed partial class MediaPlaybackService : IPluginLifecycle
{
    /// <summary>
    /// 播放器工厂，由插件作用域持有。
    /// </summary>
    private readonly MediaEngine _engine;

    /// <summary>
    /// 当前插件独立的资料读写服务。
    /// </summary>
    private readonly IPluginDataStorage _storage;

    /// <summary>
    /// 在用户结束连续调整后再提交一次音量与倍速。
    /// </summary>
    private readonly DispatcherTimer _preferenceTimer;

    /// <summary>
    /// 宿主提供的插件身份与原始调用方。
    /// </summary>
    private readonly IPluginContext _context;

    /// <summary>
    /// 宿主页面激活入口。
    /// </summary>
    private readonly INavigationService _navigation;

    /// <summary>
    /// 宿主提供的无痕状态。
    /// </summary>
    private readonly IPrivacyContext _privacy;

    /// <summary>
    /// 用于创建与解除画面绑定并串行执行页面通知的界面调度器。
    /// </summary>
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;

    /// <summary>
    /// 协调打开、关闭和停用，避免两个操作同时交接输出设备。
    /// </summary>
    private readonly SemaphoreSlim _switch = new(1, 1);

    /// <summary>
    /// 最新选片请求的序号，用于丢弃过期的准备结果。
    /// </summary>
    private long _selection;

    /// <summary>
    /// 进入插件收尾后拒绝新的播放操作。
    /// </summary>
    private bool _stopping;

    /// <summary>
    /// 本次会话的进度订阅，关闭时从原播放器移除。
    /// </summary>
    private Action? _progress;

    /// <summary>
    /// 已确认的播放偏好。
    /// </summary>
    private MediaSettingsData _settings = null!;

    /// <summary>
    /// 插件拥有的观看记录和恢复进度。
    /// </summary>
    private MediaHistoryData _history = null!;

    /// <summary>
    /// 获取当前播放会话，未打开媒体时为空。
    /// </summary>
    internal MediaPlaybackSession? CurrentSession { get; private set; }

    /// <summary>
    /// 获取插件是否已进入收尾阶段，供页面停止交付输入。
    /// </summary>
    internal bool IsStopping => _stopping;

    /// <summary>
    /// 获取插件本次运行共用的播放列表。
    /// </summary>
    internal ObservableCollection<MediaInfo> MediaInfos { get; } = [];

    /// <summary>
    /// 在界面线程通知订阅者刷新，参数为真时只需更新进度。
    /// </summary>
    internal event Action<bool>? Changed;

    /// <summary>
    /// 创建插件级播放服务，不打开文件或初始化音视频输出。
    /// </summary>
    /// <param name="engine">插件级媒体引擎。</param>
    /// <param name="storage">插件资料服务。</param>
    /// <param name="context">当前插件上下文。</param>
    /// <param name="navigation">宿主导航服务。</param>
    /// <param name="privacy">宿主隐私状态。</param>
    public MediaPlaybackService(MediaEngine engine, IPluginDataStorage storage, IPluginContext context,
        INavigationService navigation, IPrivacyContext privacy)
    {
        _engine = engine;
        _storage = storage;
        _context = context;
        _navigation = navigation;
        _privacy = privacy;
        _preferenceTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(750)
        };
        _preferenceTimer.Tick += CommitPreferences;
    }

    #region 插件生命周期

    /// <summary>
    /// 在首次使用时读取播放偏好和观看历史，列表不跨重启保存。
    /// </summary>
    /// <param name="cancellationToken">宿主初始化取消令牌。</param>
    /// <returns>资料准备完成的任务。</returns>
    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        _settings = await LoadAsync<MediaSettingsData>(cancellationToken);
        _history = await LoadAsync<MediaHistoryData>(cancellationToken);
        RemoveExpired();
    }

    /// <summary>
    /// 拒绝新操作，等待当前切换结束，关闭会话后提交更改。保存失败时允许宿主重试。
    /// </summary>
    /// <param name="cancellationToken">宿主停止取消令牌。</param>
    /// <returns>关闭会话和保存偏好的任务。</returns>
    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        if (!_dispatcher.CheckAccess())
        {
            await _dispatcher.InvokeAsync<Task>(() => StopAsync(cancellationToken).AsTask()).Task.Unwrap().ConfigureAwait(false);
            return;
        }

        _stopping = true;
        _preferenceTimer.Stop();
        await _switch.WaitAsync(cancellationToken);
        try
        {
            if (CurrentSession != null)
                await ReleaseSessionAsync(CurrentSession);
            await SaveChangesAsync(cancellationToken);
        }
        finally
        {
            _switch.Release();
        }
    }

    #endregion

    #region 播放列表与会话

    /// <summary>
    /// 添加尚未列出的媒体条目，仅在本次插件运行期间有效。
    /// </summary>
    /// <param name="path">用户选中的媒体路径。</param>
    internal void AddMediaInfo(string path)
    {
        EnsureActive();
        var uri = new Uri(path);
        if (!uri.IsFile || uri.IsUnc || !File.Exists(uri.LocalPath))
            throw new IOException($"媒体文件不可用：{path}");
        if (!MediaInfos.Any(item => item.MediaUri == uri))
            MediaInfos.Add(_engine.CreateFFmpegInfo(uri));
    }

    /// <summary>
    /// 打开选中的列表条目。
    /// </summary>
    /// <param name="info">媒体条目。</param>
    /// <param name="play">是否明确要求播放。</param>
    /// <param name="cancellationToken">页面关闭时用于取消选片的令牌。</param>
    /// <returns>打开或者复用会话的任务。</returns>
    internal Task OpenAsync(MediaInfo info, bool play, CancellationToken cancellationToken = default) =>
        OpenAsync(info.MediaUri, info, play, cancellationToken);

    /// <summary>
    /// 在后台准备媒体，在界面线程交接会话，过期请求只释放自己创建的播放器。
    /// </summary>
    /// <param name="uri">媒体地址。</param>
    /// <param name="info">调用方提供的媒体条目。</param>
    /// <param name="play">是否在切换成功后开始播放。</param>
    /// <param name="token">当前选片的取消令牌。</param>
    /// <returns>媒体切换任务。</returns>
    private async Task OpenAsync(Uri uri, MediaInfo? info, bool play, CancellationToken token)
    {
        EnsureActive();
        token.ThrowIfCancellationRequested();
        var selection = ++_selection;
        await _switch.WaitAsync(token);
        IMediaPlayer? candidate = null;
        MediaPlaybackSession? pausedForSwitch = null;
        try
        {
            CheckSelection(selection, token);
            if (!uri.IsFile || uri.IsUnc)
                throw new IOException("请选择本机媒体文件。");
            var file = new FileInfo(uri.LocalPath);
            if (!file.Exists)
                throw new FileNotFoundException("媒体文件不存在。", uri.LocalPath);
            if (CurrentSession is { } current && current.Media.MediaUri == uri)
            {
                if (current.File.Length != file.Length || current.File.LastWriteTimeUtc != file.LastWriteTimeUtc)
                    throw new IOException("文件已变化，请关闭当前会话后重新打开。");
                if (play)
                    current.Player.Play();
                return;
            }

            candidate = await Task.Run(() => _engine.OpenMedia(uri), token);
            CheckSelection(selection, token);
            var listed = MediaInfos.FirstOrDefault(item => item.MediaUri == uri);
            var media = listed ?? info ?? new MediaInfo(candidate.Info);
            if (candidate.Info.Width > 0 && candidate.Info.Height > 0)
                candidate.SetVideoOutput();
            RemoveExpired();
            var entry = _history.Entries.Find(item => string.Equals(item.FilePath, file.FullName, StringComparison.OrdinalIgnoreCase));
            if (entry is { IsCompleted: false, PositionMilliseconds: > 0 } && _settings.HistoryEnabled && !_privacy.IsPrivateMode)
            {
                if (entry.FileLength == file.Length && entry.LastWriteTimeUtc == file.LastWriteTimeUtc &&
                    entry.PositionMilliseconds < candidate.Info.Duration)
                    candidate.Seek(entry.PositionMilliseconds);
                else if (MessageBox.Show("文件已变化或进度无效，是否从头开始？", "恢复播放",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    throw new OperationCanceledException("已取消打开。");
            }

            if (candidate.Info.Channels > 0)
            {
                try
                {
                    candidate.SetAudioOutput();
                }
                catch (MmException ex) when (ex.Result == MmResult.AlreadyAllocated && CurrentSession != null)
                {
                    // 独占设备必须先关闭旧会话，已记录的位置可供用户重新打开。
                    var previous = CurrentSession;
                    await ReleaseSessionAsync(previous);
                    CheckSelection(selection, token);
                    try
                    {
                        candidate.SetAudioOutput();
                    }
                    catch (Exception deviceError)
                    {
                        throw new InvalidOperationException($"音频设备打开失败，可重新打开原媒体“{previous.Media.Title}”。", deviceError);
                    }
                }
                candidate.SetVolume(Volume);
            }
            candidate.SpeedRatio = _settings.SpeedRatio;
            CheckSelection(selection, token);
            if (play)
            {
                // 旧会话先暂停但保留设备，候选播放器启动失败时仍可恢复原会话。
                if (CurrentSession is { } previousSession &&
                    previousSession.Player.State is PlayerState.Playing or PlayerState.Buffering or PlayerState.Seeking)
                {
                    previousSession.Player.Pause();
                    pausedForSwitch = previousSession;
                }
                candidate.Play();
            }
            if (CurrentSession != null)
                await ReleaseSessionAsync(CurrentSession);

            CheckSelection(selection, token);
            var session = new MediaPlaybackSession(media, candidate, file)
            {
                RecordHistory = _settings.HistoryEnabled && !_privacy.IsPrivateMode
            };
            CurrentSession = session;
            candidate = null;
            Subscribe(session);
            if (listed == null)
                MediaInfos.Add(media);
            Changed?.Invoke(false);
        }
        finally
        {
            try
            {
                if (candidate != null)
                {
                    try
                    {
                        await candidate.StopAsync();
                    }
                    finally
                    {
                        candidate.Dispose();
                    }
                    if (!_stopping && !token.IsCancellationRequested && pausedForSwitch != null &&
                        CurrentSession == pausedForSwitch && pausedForSwitch.Player.State == PlayerState.Paused)
                        pausedForSwitch.Player.Play();
                }
            }
            finally
            {
                _switch.Release();
            }
        }
    }

    /// <summary>
    /// 关闭指定会话，插件和媒体引擎继续保留。
    /// </summary>
    /// <param name="sessionId">要关闭的会话标识。</param>
    /// <returns>播放器停止及输出释放任务。</returns>
    internal async Task CloseSessionAsync(Guid sessionId)
    {
        RequireSession(sessionId);
        ++_selection;
        await _switch.WaitAsync();
        try
        {
            await ReleaseSessionAsync(RequireSession(sessionId));
        }
        finally
        {
            _switch.Release();
        }
    }

    /// <summary>
    /// 先解除画面和事件关联，再等待停止并释放播放器。失败时保留未释放的会话以便重试。
    /// </summary>
    /// <param name="session">当前待关闭的会话。</param>
    /// <returns>本次会话的停止和释放任务。</returns>
    private async Task ReleaseSessionAsync(MediaPlaybackSession session)
    {
        var player = session.Player;
        var completed = player.State == PlayerState.Completed;
        var position = player.Position;
        player.Playback -= _progress;
        player.PlayerStateChanged -= OnStateChanged;
        _progress = null;
        CurrentSession = null;
        try
        {
            Changed?.Invoke(false);
            await player.StopAsync();
            session.Media.MediaWatchedPosition = completed ? 0 : position;
            RecordPosition(session, completed, position);
            await SaveChangesAsync(CancellationToken.None);
            player.Dispose();
            Changed?.Invoke(false);
        }
        catch
        {
            CurrentSession = session;
            Subscribe(session);
            Changed?.Invoke(false);
            throw;
        }
    }

    /// <summary>
    /// 在每个异步准备阶段结束后检查请求是否仍然有效。
    /// </summary>
    /// <param name="selection">打开媒体时取得的请求序号。</param>
    /// <param name="token">当前选片的取消令牌。</param>
    private void CheckSelection(long selection, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_stopping || selection != _selection)
            throw new OperationCanceledException("选片请求已取消。");
    }

    #endregion

    #region 会话控制

    /// <summary>
    /// 获取或设置音量，只在没有音频输出时使用保留值。
    /// </summary>
    internal float Volume
    {
        get => CurrentSession is { } session && session.Player.Info.Channels > 0 ? session.Player.GetVolume() : _settings.Volume;
        set
        {
            EnsureActive();
            value = Math.Clamp(value, 0, 1);
            if (Volume == value)
                return;
            if (CurrentSession is { } session && session.Player.Info.Channels > 0)
                session.Player.SetVolume(value);
            _settings.Volume = value;
            QueuePreferences();
            Changed?.Invoke(false);
        }
    }

    /// <summary>
    /// 获取或更改用户偏好，长按快进不调用此属性。
    /// </summary>
    internal double PreferredSpeed
    {
        get => _settings.SpeedRatio;
        set
        {
            if (value is < 0.5 or > 3 || !double.IsFinite(value) || _settings.SpeedRatio == value)
                return;
            SpeedRatio = value;
            _settings.SpeedRatio = value;
            QueuePreferences();
        }
    }

    /// <summary>
    /// 合并同一轮持续调整。
    /// </summary>
    private void QueuePreferences()
    {
        _settingsChanged = true;
        _preferenceTimer.Stop();
        _preferenceTimer.Start();
    }

    /// <summary>
    /// 等待正在进行的切换后提交已确认的偏好。
    /// </summary>
    /// <param name="sender">合并写入计时器。</param>
    /// <param name="e">到期通知。</param>
    private async void CommitPreferences(object? sender, EventArgs e)
    {
        _preferenceTimer.Stop();
        await _switch.WaitAsync();
        try
        {
            if (!_stopping && _settingsChanged)
                await SaveChangesAsync(CancellationToken.None);
        }
        catch (IOException error)
        {
            MessageBox.Show(error.Message, "播放偏好未保存");
        }
        finally
        {
            _switch.Release();
        }
    }

    /// <summary>
    /// 获取或设置播放倍速。
    /// </summary>
    internal double SpeedRatio
    {
        get => CurrentSession?.Player.SpeedRatio ?? _settings.SpeedRatio;
        set
        {
            EnsureActive();
            if (SpeedRatio == value)
                return;
            if (CurrentSession != null)
                CurrentSession.Player.SpeedRatio = value;
            Changed?.Invoke(false);
        }
    }

    /// <summary>
    /// 播放指定会话，已播放时由播放器保持现状。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    internal void Play(Guid sessionId) => RequireSession(sessionId).Player.Play();

    /// <summary>
    /// 暂停指定会话，保留画面、音频设备和播放位置。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    internal void Pause(Guid sessionId)
    {
        if (_stopping)
            return;
        var player = RequireSession(sessionId).Player;
        if (player.State is PlayerState.Playing or PlayerState.Buffering or PlayerState.Seeking)
            player.Pause();
    }

    /// <summary>
    /// 请求指定会话跳转，观看位置只采用播放器实际回报的结果。
    /// </summary>
    /// <param name="sessionId">目标会话标识。</param>
    /// <param name="position">目标位置，单位为毫秒。</param>
    internal void Seek(Guid sessionId, long position) => RequireSession(sessionId).Player.Seek(position);

    /// <summary>
    /// 限定会话操作在界面线程发起，并拒绝停用后的请求。
    /// </summary>
    private void EnsureActive()
    {
        _dispatcher.VerifyAccess();
        if (_stopping)
            throw new InvalidOperationException("播放插件正在停止。");
    }

    /// <summary>
    /// 验证操作仍属于当前会话，拒绝切换前的迟到指令。
    /// </summary>
    /// <param name="sessionId">操作指向的会话标识。</param>
    /// <returns>仍有效的播放会话。</returns>
    private MediaPlaybackSession RequireSession(Guid sessionId)
    {
        EnsureActive();
        if (CurrentSession == null || CurrentSession.SessionId != sessionId)
            throw new InvalidOperationException("播放会话已结束。");
        return CurrentSession;
    }

    #endregion

    #region 播放通知

    /// <summary>
    /// 按会话绑定回调，提前创建进度委托，避免每帧捕获页面对象。
    /// </summary>
    /// <param name="session">当前会话。</param>
    private void Subscribe(MediaPlaybackSession session)
    {
        // 同一会话最多排队一次进度刷新，界面实际执行时直接读取最新位置。
        int pending = 0;
        Action refresh = () =>
        {
            Volatile.Write(ref pending, 0);
            Refresh(session.Player, true);
        };
        _progress = () =>
        {
            if (Interlocked.Exchange(ref pending, 1) == 0)
                _dispatcher.InvokeAsync(refresh, DispatcherPriority.Background);
        };
        session.Player.Playback += _progress;
        session.Player.PlayerStateChanged += OnStateChanged;
    }

    /// <summary>
    /// 将播放状态变化派发到界面线程。
    /// </summary>
    /// <param name="player">产生事件的播放器。</param>
    /// <param name="state">播放器报告的状态。</param>
    private void OnStateChanged(IMediaPlayer player, PlayerState state)
    {
        _dispatcher.InvokeAsync(() => Refresh(player, false));
    }

    /// <summary>
    /// 仅处理当前播放器的通知，已解绑的页面不会接收排队期间产生的旧事件。
    /// </summary>
    /// <param name="player">发起通知的播放器。</param>
    /// <param name="progressOnly">是否只更新播放进度。</param>
    private void Refresh(IMediaPlayer player, bool progressOnly)
    {
        if (_stopping || CurrentSession is not { } session || session.Player != player)
            return;

        if (!_settings.HistoryEnabled || _privacy.IsPrivateMode)
            session.RecordHistory = false;
        session.Media.MediaWatchedPosition = player.State == PlayerState.Completed ? 0 : player.Position;
        Changed?.Invoke(progressOnly);
    }

    #endregion
}
