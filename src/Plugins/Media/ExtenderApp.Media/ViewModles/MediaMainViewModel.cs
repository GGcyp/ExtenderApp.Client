using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.Input;
using ExtenderApp.Contracts;
using ExtenderApp.FFmpegEngines;
using ExtenderApp.FFmpegEngines.Medias;
using ExtenderApp.Media.Models;
using ExtenderApp.ViewModels;

namespace ExtenderApp.Media.ViewModels
{
    /// <summary>
    /// 将当前播放会话绑定到视频页面，并在页面离开时解除订阅。
    /// </summary>
    public class MediaMainViewModel : ExtenderAppViewModel
    {
        /// <summary>
        /// 每次按键调整的音量比例。
        /// </summary>
        private const float VolumeStep = 0.05f;

        /// <summary>
        /// 由插件作用域管理的播放服务。
        /// </summary>
        private readonly MediaPlaybackService _playback;

        internal MediaPlaybackService Playback => _playback;

        /// <summary>
        /// 长按右方向键临时加速前的播放倍速。
        /// </summary>
        private double? _speedBeforeHold;

        /// <summary>
        /// 尚未完成的选片命令数，包括已取消但仍在清理的请求。
        /// </summary>
        private int _openingCount;

        /// <summary>
        /// 页面关闭时用于等待所有选片请求完成清理。
        /// </summary>
        private TaskCompletionSource? _openingsFinished;

        #region 页面绑定

        /// <summary>
        /// 获取插件本次运行共用的播放列表。
        /// </summary>
        public ObservableCollection<MediaInfo> MediaInfos => _playback.MediaInfos;

        /// <summary>
        /// 获取当前会话已有的视频输出，页面关闭后断开位图绑定。
        /// </summary>
        public BitmapSource? Bitmap => IsDisposed ? null : _playback.CurrentSession?.Player.GetBitmapSource();

        /// <summary>
        /// 获取当前媒体。
        /// </summary>
        public MediaInfo? SelectedVideoInfo => _playback.CurrentSession?.Media;

        /// <summary>
        /// 获取播放器实际位置。
        /// </summary>
        public TimeSpan Position => TimeSpan.FromMilliseconds(_playback.CurrentSession?.Player.Position ?? 0);

        /// <summary>
        /// 获取当前媒体的总时长。
        /// </summary>
        public TimeSpan TotalTime => TimeSpan.FromMilliseconds(_playback.CurrentSession?.Player.Info.Duration ?? 0);

        /// <summary>
        /// 获取当前的播放状态。
        /// </summary>
        public PlayerState State => _playback.CurrentSession?.Player.State ?? PlayerState.Uninitialized;

        /// <summary>
        /// 获取播放器是否处于播放或缓冲状态。
        /// </summary>
        public bool IsPlaying => State is PlayerState.Playing or PlayerState.Buffering;

        /// <summary>
        /// 获取或调整音量。
        /// </summary>
        public float Volume
        {
            get => _playback.Volume;
            set
            {
                if (!IsDisposed && !_playback.IsStopping && value != _playback.Volume)
                    _playback.Volume = Math.Clamp(value, 0f, 1f);
            }
        }

        /// <summary>
        /// 获取界面显示的音量百分比。
        /// </summary>
        public int VolumePercent => (int)Math.Round(Volume * 100.0f);


        /// <summary>
        /// 控制栏可选择的固定倍速。
        /// </summary>
        public IReadOnlyList<double> Speeds { get; } = [0.5, 0.75, 1, 1.25, 1.5, 1.75, 2, 2.5, 3];

        /// <summary>
        /// 用户选择的长期播放倍速，不受临时加速影响。
        /// </summary>
        public double PreferredSpeed
        {
            get => _playback.PreferredSpeed;
            set
            {
                if (IsDisposed || _playback.IsStopping)
                    return;
                RestoreSpeed();
                _playback.PreferredSpeed = value;
            }
        }

        /// <summary>
        /// 获取或调整快进与快退的秒数。
        /// </summary>
        public int JumpTime { get; set; } = 10;

        /// <summary>
        /// 获取进度条定位命令。
        /// </summary>
        public RelayCommand<double> PositionChangeCommand { get; }

        /// <summary>
        /// 获取关闭当前播放会话的命令。
        /// </summary>
        public AsyncRelayCommand StopCommand { get; }

        /// <summary>
        /// 获取切换播放和暂停的命令。
        /// </summary>
        public RelayCommand MediaStateChangeCommand { get; }

        /// <summary>
        /// 获取快进命令。
        /// </summary>
        public RelayCommand FastForwardCommand { get; }

        /// <summary>
        /// 获取选择媒体并播放的命令。
        /// </summary>
        public AsyncRelayCommand<MediaInfo> OpenMediaInfoCommand { get; }

        /// <summary>
        /// 初始化页面命令。再次打开页面时直接绑定原会话。
        /// </summary>
        /// <param name="playback">当前插件的播放服务。</param>
        public MediaMainViewModel(MediaPlaybackService playback)
        {
            _playback = playback;
            PositionChangeCommand = new(Seek);
            StopCommand = new(StopAsync);
            MediaStateChangeCommand = new(ChangeMediaState);
            FastForwardCommand = new(() => Seek(Position.TotalSeconds + JumpTime));
            OpenMediaInfoCommand = new(OpenMediaAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        }

        /// <summary>
        /// 订阅页面活动期间的播放变化及快捷键。
        /// </summary>
        /// <param name="serviceProvider">插件作用域的服务提供者。</param>
        public override void Inject(IServiceProvider serviceProvider)
        {
            base.Inject(serviceProvider);
            _playback.Changed += RefreshPlayback;
            SubscribeMessage<KeyDownEvent>(OnKeyDown);
            SubscribeMessage<KeyUpEvent>(OnKeyUp);
        }

        /// <summary>
        /// 在界面线程刷新会话绑定，普通进度回调只更新位置。
        /// </summary>
        /// <param name="positionOnly">是否仅有播放进度变化。</param>
        private void RefreshPlayback(bool positionOnly)
        {
            if (IsDisposed)
                return;

            OnPropertyChanged(nameof(Position));
            if (positionOnly)
                return;

            OnPropertyChanged(nameof(Bitmap));
            OnPropertyChanged(nameof(SelectedVideoInfo));
            OnPropertyChanged(nameof(TotalTime));
            OnPropertyChanged(nameof(State));
            OnPropertyChanged(nameof(IsPlaying));
            OnPropertyChanged(nameof(Volume));
            OnPropertyChanged(nameof(VolumePercent));
        }

        #endregion

        #region 播放命令

        /// <summary>
        /// 将所选文件交给插件的共享播放列表。
        /// </summary>
        /// <param name="mediaArray">所选媒体文件路径。</param>
        public void AddMediaInfo(string[] mediaArray)
        {
            if (IsDisposed || _playback.IsStopping)
                return;

            List<string>? failures = null;
            foreach (var path in mediaArray)
            {
                try
                {
                    _playback.AddMediaInfo(path);
                }
                catch (Exception error)
                {
                    (failures ??= []).Add($"{path}：{error.Message}");
                }
            }
            if (failures != null)
                MessageBox.Show(string.Join(Environment.NewLine, failures), "以下媒体未能加入播放列表");
        }

        /// <summary>
        /// 打开指定媒体，新的选择或页面关闭会取消上一次请求。
        /// </summary>
        /// <param name="media">用户选择的媒体。</param>
        /// <param name="cancellationToken">本次打开操作的取消令牌。</param>
        /// <returns>包括选片及取消清理在内的任务。</returns>
        private async Task OpenMediaAsync(MediaInfo? media, CancellationToken cancellationToken)
        {
            if (media == null || IsDisposed || _playback.IsStopping)
                return;

            _openingCount++;
            try
            {
                RestoreSpeed();
                await _playback.OpenAsync(media, true, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // 用户改选或离开页面，无需提示打开失败。
            }
            catch (Exception ex)
            {
                ReportError("打开媒体失败", ex);
            }
            finally
            {
                if (--_openingCount == 0)
                    _openingsFinished?.TrySetResult();
            }
        }

        /// <summary>
        /// 关闭用户发出停止命令时的会话。
        /// </summary>
        /// <returns>等待播放器停止并释放资源的任务。</returns>
        private async Task StopAsync()
        {
            if (IsDisposed || _playback.IsStopping)
                return;

            OpenMediaInfoCommand.Cancel();
            RestoreSpeed();
            if (_playback.CurrentSession is not { } session)
                return;

            try
            {
                await _playback.CloseSessionAsync(session.SessionId);
            }
            catch (Exception ex)
            {
                ReportError("停止播放失败", ex);
            }
        }

        /// <summary>
        /// 将命令失败写入日志，页面仍活动时向用户提示原因。
        /// </summary>
        /// <param name="message">操作失败的说明。</param>
        /// <param name="error">操作异常。</param>
        private void ReportError(string message, Exception error)
        {
            LogError(error, message);
            if (!IsDisposed)
                MessageBox.Show(error.Message, message);
        }

        /// <summary>
        /// 根据当前会话的实际状态切换播放和暂停。
        /// </summary>
        private void ChangeMediaState()
        {
            if (IsDisposed || _playback.IsStopping || _playback.CurrentSession is not { } session)
                return;

            if (IsPlaying)
                _playback.Pause(session.SessionId);
            else
                _playback.Play(session.SessionId);
        }

        /// <summary>
        /// 将界面进度转换为毫秒，提交给当前会话。
        /// </summary>
        /// <param name="seconds">以秒表示的目标位置。</param>
        private void Seek(double seconds)
        {
            if (!IsDisposed && !_playback.IsStopping && _playback.CurrentSession is { } session)
                _playback.Seek(session.SessionId, (long)TimeSpan.FromSeconds(seconds).TotalMilliseconds);
        }

        #endregion

        #region 页面快捷键

        /// <summary>
        /// 处理播放、临时加速与音量快捷键。
        /// </summary>
        /// <param name="sender">消息发送者。</param>
        /// <param name="e">按键事件。</param>
        private void OnKeyDown(object? sender, KeyDownEvent e)
        {
            if (IsDisposed || _playback.IsStopping)
                return;

            switch (e.Key)
            {
                case Key.Right when e.IsRepeat && !_speedBeforeHold.HasValue && _playback.CurrentSession != null:
                    _speedBeforeHold = _playback.SpeedRatio;
                    _playback.SpeedRatio = 2;
                    break;
                case Key.Space when !e.IsRepeat:
                    ChangeMediaState();
                    break;
                case Key.Up:
                    Volume += VolumeStep;
                    break;
                case Key.Down:
                    Volume -= VolumeStep;
                    break;
            }
        }

        /// <summary>
        /// 处理快进、快退与结束临时加速。
        /// </summary>
        /// <param name="sender">消息发送者。</param>
        /// <param name="e">按键事件。</param>
        private void OnKeyUp(object? sender, KeyUpEvent e)
        {
            if (IsDisposed || _playback.IsStopping)
                return;

            switch (e.Key)
            {
                case Key.Left:
                    Seek(Position.TotalSeconds - JumpTime);
                    break;
                case Key.Right when _speedBeforeHold.HasValue:
                    RestoreSpeed();
                    break;
                case Key.Right:
                    Seek(Position.TotalSeconds + JumpTime);
                    break;
            }
        }

        /// <summary>
        /// 在按键松开或页面离开时结束临时加速。
        /// </summary>
        private void RestoreSpeed()
        {
            if (_playback.IsStopping || _speedBeforeHold is not double speed)
                return;

            _speedBeforeHold = null;
            _playback.SpeedRatio = speed;
        }

        #endregion

        #region 页面释放

        /// <summary>
        /// 先阻止页面回调并解绑位图，再等待已发出的命令完成，保留暂停的会话。
        /// </summary>
        /// <returns>页面操作全部退出后的完成任务。</returns>
        protected override async ValueTask DisposeAsyncManagedResources()
        {
            DisposeManagedResources();
            if (_openingCount != 0)
            {
                _openingsFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
                await _openingsFinished.Task;
                // 取消发生在会话提交期间时，新的播放器仍可能已接管输出。
                PauseSession();
            }
            if (StopCommand.ExecutionTask is { IsCompleted: false } stopping)
                await stopping;
        }

        /// <summary>
        /// 取消选片和页面订阅，仅断开画面绑定，播放器仍归插件所有。
        /// </summary>
        protected override void DisposeManagedResources()
        {
            _playback.Changed -= RefreshPlayback;
            UnsubscribeMessage<KeyDownEvent>(OnKeyDown);
            UnsubscribeMessage<KeyUpEvent>(OnKeyUp);
            OpenMediaInfoCommand.Cancel();
            OnPropertyChanged(nameof(Bitmap));
            RestoreSpeed();
            PauseSession();
        }

        /// <summary>
        /// 暂停正在输出的会话，保留后续打开页面所需的媒体与位置。
        /// </summary>
        private void PauseSession()
        {
            if (_playback.CurrentSession is { } session && State is PlayerState.Playing or PlayerState.Buffering or PlayerState.Seeking)
                _playback.Pause(session.SessionId);
        }

        #endregion
    }
}
