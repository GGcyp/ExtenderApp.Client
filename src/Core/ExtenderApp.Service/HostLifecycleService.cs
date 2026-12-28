using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 在界面线程协调必要服务启动、首次呈现及退出收尾。
/// </summary>
internal sealed class HostLifecycleService : IHostLifecycleService
{
    /// <summary>
    /// 宿主启动项。
    /// </summary>
    private readonly IStartupExecuter _startup;

    /// <summary>
    /// 主窗口管理服务。
    /// </summary>
    private readonly IMainWindowService _windows;

    /// <summary>
    /// 插件发现和收尾服务。
    /// </summary>
    private readonly PluginService _plugins;

    /// <summary>
    /// 宿主界面调度器。
    /// </summary>
    private readonly IDispatcherService _dispatcher;

    /// <summary>
    /// 启动期间允许主窗关闭请求取消等待。
    /// </summary>
    private CancellationTokenSource? _starting;

    /// <summary>
    /// 界面线程上共享的退出任务。
    /// </summary>
    private Task<bool>? _exit;

    /// <summary>
    /// 供交接线程读取的生命周期状态。
    /// </summary>
    private volatile HostState _state = HostState.Starting;

    /// <summary>
    /// 当前宿主状态。
    /// </summary>
    public HostState State => _state;

    /// <summary>
    /// 在开始发现插件前解析全部必要服务。
    /// </summary>
    /// <param name="startup">启动执行器。</param>
    /// <param name="windows">主窗管理服务。</param>
    /// <param name="plugins">插件服务。</param>
    /// <param name="dispatcher">界面调度器。</param>
    /// <param name="navigation">需预先就绪的导航服务。</param>
    public HostLifecycleService(IStartupExecuter startup, IMainWindowService windows,
        PluginService plugins, IDispatcherService dispatcher, INavigationService navigation)
    {
        _startup = startup;
        _windows = windows;
        _plugins = plugins;
        _dispatcher = dispatcher;
        _ = navigation;
    }

    #region 启动

    /// <summary>
    /// 初始化必要服务、发现插件并等待首页就绪。
    /// </summary>
    /// <param name="cancellationToken">启动取消令牌。</param>
    /// <returns>供桌面入口处理启动请求的用户能力服务。</returns>
    public async Task<ICapabilityService> StartAsync(CancellationToken cancellationToken)
    {
        if (!_dispatcher.CheckAccess() || _state != HostState.Starting || _starting != null)
            throw new InvalidOperationException("宿主只能在界面线程启动一次。");

        using var starting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _starting = starting;
        try
        {
            starting.Token.ThrowIfCancellationRequested();
            await _startup.ExecuteAsync();
            await _plugins.InitializeAsync(starting.Token);
            starting.Token.ThrowIfCancellationRequested();
            await _windows.CreateMainWindow().ShowHomeAsync(starting.Token);
            starting.Token.ThrowIfCancellationRequested();
            _state = HostState.Ready;
            return _plugins.UserCapabilities;
        }
        catch (Exception startupError)
        {
            _state = HostState.Stopping;
            try
            {
                await _plugins.StopAllAsync();
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(startupError, cleanupError);
            }
            finally
            {
                _state = HostState.Stopped;
            }
            if (startupError is OperationCanceledException && !starting.IsCancellationRequested)
                throw new InvalidOperationException("必要服务意外取消了启动。", startupError);
            throw;
        }
        finally
        {
            _starting = null;
        }
    }

    #endregion

    #region 退出

    /// <summary>
    /// 在界面线程合并退出请求，启动期间转为取消启动。
    /// </summary>
    /// <returns>已完成停止或受理启动取消时返回真。</returns>
    public async Task<bool> RequestExitAsync()
    {
        await _dispatcher.SwitchToMainThreadAsync();
        if (_state == HostState.Starting)
        {
            _starting?.Cancel();
            return true;
        }
        if (_exit != null)
            return await _exit;
        if (_state != HostState.Ready)
            return _state == HostState.Stopped;

        return await (_exit = ExitAsync(_windows.CurrentMainWindow!));
    }

    /// <summary>
    /// 等待当前关闭事件返回后收集退出影响，确认后才停止插件。
    /// </summary>
    /// <param name="window">发起退出的主窗。</param>
    /// <returns>是否已完成收尾。</returns>
    private async Task<bool> ExitAsync(IMainWindow window)
    {
        _state = HostState.ConfirmingExit;
        await Task.Yield();
        window.IsEnabled = false;
        try
        {
            var checks = await ConfirmAsync(window);
            if (checks == null)
                return false;

            while (true)
            {
                _state = HostState.Stopping;
                try
                {
                    await WaitForExitAsync(_plugins.StopAllAsync(), window);
                    break;
                }
                catch (Exception error)
                {
                    _state = HostState.StopFailed;
                    var details = error is AggregateException aggregate
                        ? string.Join(Environment.NewLine, aggregate.Flatten().InnerExceptions.Select(item => item.Message))
                        : error.Message;
                    if (!window.RetryExit($"{details}\n\n{_plugins.GetShutdownStatus(checks)}"))
                        return false;
                }
            }

            _state = HostState.Stopped;
            window.Close();
            return true;
        }
        finally
        {
            if (_state != HostState.Stopped)
            {
                if (_state == HostState.StopFailed)
                    _plugins.ResumeAfterFailedShutdown();
                _state = HostState.Ready;
                _exit = null;
                window.IsEnabled = true;
            }
        }
    }

    /// <summary>
    /// 只检查运行中的插件，检查失败时允许重试或返回。
    /// </summary>
    /// <param name="window">确认窗口。</param>
    /// <returns>已确认的退出影响，取消时返回空引用。</returns>
    private async Task<IReadOnlyList<PluginExitCheckResult>?> ConfirmAsync(IMainWindow window)
    {
        while (true)
        {
            try
            {
                var check = _plugins.CheckExitAsync(CancellationToken.None);
                await WaitForExitAsync(check, window);
                var results = await check;
                if (results.Count == 0)
                    return results;

                var summary = string.Join("\n\n", results.Select(item =>
                    item.PluginId + "\n" + string.Join("\n", new[]
                    {
                        string.IsNullOrWhiteSpace(item.ActiveTasks) ? null : $"活动任务：{item.ActiveTasks}",
                        string.IsNullOrWhiteSpace(item.UnsavedChanges) ? null : $"尚未保存：{item.UnsavedChanges}",
                        item.Impact
                    }.Where(line => !string.IsNullOrWhiteSpace(line)))));
                return window.ConfirmExit(summary) ? results : null;
            }
            catch (Exception error)
            {
                if (!window.RetryExit(error.Message))
                    return null;
            }
        }
    }

    /// <summary>
    /// 等待当前阶段结束，超时只提示进度。
    /// </summary>
    /// <param name="work">当前退出任务。</param>
    /// <param name="window">显示提示的主窗。</param>
    /// <returns>实际工作结束的任务。</returns>
    private async Task WaitForExitAsync(Task work, IMainWindow window)
    {
        while (!work.IsCompleted)
        {
            await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10)));
            if (!work.IsCompleted)
                window.NotifySlowExit(_state == HostState.ConfirmingExit
                    ? "正在检查活动任务和未保存的修改。" : _plugins.GetShutdownStatus());
        }
        await work;
    }

    #endregion
}
