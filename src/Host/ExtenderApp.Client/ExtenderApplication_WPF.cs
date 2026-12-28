using System.Diagnostics;
using System.IO;
using System.Runtime.Loader;
using System.Windows;
using System.Windows.Threading;
using WindowState = System.Windows.WindowState;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using ExtenderApp.Abstract;
using ExtenderApp.Media.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ExtenderApp;

/// <summary>
/// 管理 WPF 线程、启动交接和宿主根容器的生命周期。
/// </summary>
internal sealed class ExtenderApplication_WPF : Application
{
    /// <summary>
    /// 由入口线程持有的实例协调器。
    /// </summary>
    private readonly SingleInstanceCoordinator _instance;

    /// <summary>
    /// 首个进程传入的打开请求。
    /// </summary>
    private readonly StartupRequest _initial;

    /// <summary>
    /// 等待主窗就绪或启动失败的交接信号。
    /// </summary>
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// 启动取消信号。
    /// </summary>
    private readonly CancellationTokenSource _startup = new();

    /// <summary>
    /// 宿主依赖的原生程序集加载上下文。
    /// </summary>
    private readonly AssemblyLoadContext _context = new("ExtenderApp_WPF", true);

    /// <summary>
    /// 宿主根容器。
    /// </summary>
    private AutofacServiceProvider? _root;

    /// <summary>
    /// 业务生命周期服务。
    /// </summary>
    private IHostLifecycleService? _host;

    /// <summary>
    /// 仅由宿主启动流程交付的用户能力入口，不注册到插件容器。
    /// </summary>
    private ICapabilityService? _userCapabilities;

    /// <summary>
    /// 基础设施就绪后可用的日志。
    /// </summary>
    private ILogger<ExtenderApplication_WPF>? _logger;

    /// <summary>
    /// 绑定主实例，禁止窗口提前结束调度循环。
    /// </summary>
    /// <param name="instance">主实例协调器。</param>
    /// <param name="initial">首次启动请求。</param>
    public ExtenderApplication_WPF(SingleInstanceCoordinator instance, StartupRequest initial)
    {
        _instance = instance;
        _initial = initial;
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
    }

    #region 宿主启动

    /// <summary>
    /// 先开始监听，再等待主窗口就绪并处理首个请求。
    /// </summary>
    /// <param name="e">启动事件。</param>
    protected override async void OnStartup(StartupEventArgs e)
    {
        var elapsed = Stopwatch.StartNew();
        try
        {
            base.OnStartup(e);
            _instance.StartListening(ReceiveAsync);
            var startup = InitializeAsync(_startup.Token);
            while (!startup.IsCompleted && !_startup.IsCancellationRequested)
            {
                await Task.WhenAny(startup, Task.Delay(TimeSpan.FromSeconds(30)));
                if (!startup.IsCompleted && !_startup.IsCancellationRequested &&
                    MessageBox.Show("宿主仍在启动。是否继续等待？选择“否”取消启动。",
                        "启动耗时较长", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.No
                    && !startup.IsCompleted)
                    _startup.Cancel();
            }
            await startup;
        }
        catch (Exception error)
        {
            _ready.TrySetResult(false);
            bool cancelled = error is OperationCanceledException && (_startup.IsCancellationRequested
                || _host?.State == HostState.Stopped);
            if (!cancelled)
            {
                _logger?.LogError(error, "宿主启动失败");
                MessageBox.Show(error.GetBaseException().Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            await Task.Yield();
            await FinishAsync(cancelled ? 0 : 1);
            return;
        }

        _logger!.LogInformation("首页已就绪，启动耗时 {Elapsed} 毫秒", elapsed.ElapsedMilliseconds);
        try
        {
            var result = await HandleAsync(_initial, _startup.Token);
            if (!result.Accepted)
                MessageBox.Show(result.Message, "启动请求未受理", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (OperationCanceledException) when (_startup.IsCancellationRequested)
        {
            // 主窗已关闭，首次请求不再交付。
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "启动请求处理失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _ready.TrySetResult(true);
        }
    }

    /// <summary>
    /// 检查部署目录，在后台加载依赖后回到界面线程注册服务。
    /// </summary>
    /// <param name="token">启动取消令牌。</param>
    /// <returns>首页就绪任务。</returns>
    private async Task InitializeAsync(CancellationToken token)
    {
        await Task.Run(() =>
        {
            if (!Directory.Exists(ProgramDirectory.LibPath))
                throw new DirectoryNotFoundException($"缺少宿主库目录 {ProgramDirectory.LibPath}");
            UserDataDirectory.CheckDirectory(UserDataDirectory.RootPath, create: true);
            foreach (var path in Directory.EnumerateFiles(ProgramDirectory.PackPath, "*.dll", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                _context.LoadFromAssemblyPath(path);
            }
        }, token);

        Dispatcher.VerifyAccess();
        if (SynchronizationContext.Current is not DispatcherSynchronizationContext)
            throw new InvalidOperationException("未取得 WPF 界面调度上下文。");

        token.ThrowIfCancellationRequested();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
            .SetBasePath(ProgramDirectory.AppRootPath)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
            .AddEnvironmentVariables().Build());
        var registrationContext = SynchronizationContext.Current;
        await Task.Run(() => _context.LoadAssemblyAndStartupFormFolderPath(
            ProgramDirectory.LibPath, services, registrationContext, token), token);
        token.ThrowIfCancellationRequested();
        var builder = new ContainerBuilder();
        builder.Populate(services);
        _root = new AutofacServiceProvider(builder.Build());
        _root.GetRequiredService<IConfiguration>();
        _logger = _root.GetRequiredService<ILogger<ExtenderApplication_WPF>>();
        _host = _root.GetRequiredService<IHostLifecycleService>();
        _userCapabilities = await _host.StartAsync(token);
        MainWindow.Closed += OnMainWindowClosed;
    }

    #endregion

    #region 请求交接

    /// <summary>
    /// 等待首页可用，退出时明确拒绝新交接。
    /// </summary>
    /// <param name="request">来自次实例的请求。</param>
    /// <param name="token">交接截止令牌。</param>
    /// <returns>受理和处理结果。</returns>
    private async Task<StartupRequestResult> ReceiveAsync(StartupRequest request, CancellationToken token)
    {
        if (!await _ready.Task.WaitAsync(token).ConfigureAwait(false))
            return new(false, false, "主实例启动未完成，无法交接。");

        return await HandleAsync(request, token).ConfigureAwait(false);
    }

    /// <summary>
    /// 首次启动和重复启动共用激活及参数处理流程。
    /// </summary>
    /// <param name="request">原始启动请求。</param>
    /// <param name="token">请求取消令牌。</param>
    /// <returns>受理状态和实际处理结果。</returns>
    private async Task<StartupRequestResult> HandleAsync(StartupRequest request, CancellationToken token)
    {
        if (_host?.State != HostState.Ready)
            return new(false, false, "主实例正在退出，无法接收启动请求。");

        string failure = request.Arguments.Length == 0 ? string.Empty
            : await Task.Run(() => OpenTargetsAsync(request, token), token).WaitAsync(token).ConfigureAwait(false);

        return await Dispatcher.InvokeAsync(() =>
        {
            if (_host.State != HostState.Ready)
                return new StartupRequestResult(false, false, "主实例正在退出，无法接收启动请求。");

            var window = MainWindow;
            if (window.WindowState == WindowState.Minimized)
                window.WindowState = WindowState.Normal;
            if (!window.IsActive && !window.Activate())
                failure = ("系统未允许激活主窗口，请从任务栏切换。\n" + failure).TrimEnd();

            if (failure.Length != 0)
            {
                // 管道答复不等待用户关闭提示框。
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (window.IsVisible)
                        MessageBox.Show(window, failure, "启动请求未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                }, DispatcherPriority.Background);
            }
            return new StartupRequestResult(true, failure.Length == 0, failure);
        }, DispatcherPriority.Normal, token);
    }

    /// <summary>
    /// 按来源目录解析本机视频和种子并通过能力代理打开，汇总未处理目标。
    /// </summary>
    /// <param name="request">原始参数及工作目录。</param>
    /// <param name="token">交接取消令牌。</param>
    /// <returns>各类未打开目标的汇总。</returns>
    private async Task<string> OpenTargetsAsync(StartupRequest request, CancellationToken token)
    {
        string? failure = null;
        int files = 0, folders = 0, links = 0, invalid = 0;
        foreach (string argument in request.Arguments)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(argument) || argument.StartsWith('-')
                || argument.StartsWith(@"\\?\", StringComparison.Ordinal)
                || argument.StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                invalid++;
                continue;
            }
            if (!Path.IsPathFullyQualified(argument) && Uri.TryCreate(argument, UriKind.Absolute, out var uri))
            {
                if (uri.Scheme is "http" or "https" or "magnet")
                    links++;
                else
                    invalid++;
                continue;
            }
            try
            {
                var path = Path.GetFullPath(argument, request.WorkingDirectory);
                if (File.Exists(path))
                {
                    if (string.Equals(Path.GetExtension(path), ".torrent", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_host?.State != HostState.Ready)
                            return "宿主正在退出，剩余文件未打开。";
                        var preview = await _userCapabilities!.Get<ExtenderApp.Torrents.Contracts.ITorrentService>()
                            .PreviewAsync(path, token).ConfigureAwait(false);
                        if (!preview.IsSuccess)
                        {
                            files++;
                            failure ??= preview.Message;
                        }
                        continue;
                    }
                    if (Path.GetExtension(path).ToLowerInvariant() is not
                        (".mp4" or ".mkv" or ".mov" or ".avi" or ".webm" or ".m4v" or ".wmv" or ".flv" or ".ts"))
                    {
                        files++;
                        continue;
                    }
                    if (_host?.State != HostState.Ready)
                        return "宿主正在退出，剩余文件未打开。";

                    var opened = await _userCapabilities!.Get<IMediaPlayer>()
                        .OpenAsync(new OpenMediaRequest(path, Show: true, Play: false), token).ConfigureAwait(false);
                    if (!opened.IsSuccess)
                    {
                        files++;
                        failure ??= opened.Message;
                    }
                }
                else if (Directory.Exists(path))
                    folders++;
                else
                    invalid++;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
            {
                invalid++;
            }
        }

        var message = files + folders + links == 0 ? string.Empty
            : $"未打开 {files} 个文件、{folders} 个目录、{links} 个链接。";
        if (failure != null)
            message += "\n" + failure;
        if (invalid != 0)
            message += $"\n有 {invalid} 个目标不存在、无法访问或格式不支持。";
        return message.TrimStart();
    }

    #endregion

    #region 宿主退出

    /// <summary>
    /// 系统允许取消会话结束时先走统一退出流程。
    /// </summary>
    /// <param name="e">系统会话结束参数。</param>
    protected override async void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        e.Cancel = true;
        if (_host == null || _host.State == HostState.Starting)
        {
            _startup.Cancel();
            return;
        }

        try
        {
            await _host.RequestExitAsync();
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "退出失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 在窗口关闭事件全部返回后释放根容器。
    /// </summary>
    /// <param name="sender">主窗口。</param>
    /// <param name="e">关闭事件。</param>
    private async void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window window)
            window.Closed -= OnMainWindowClosed;
        await Task.Yield();
        await FinishAsync(0);
    }

    /// <summary>
    /// 先结束交接和剩余窗口，再异步释放根容器并退出调度循环。
    /// </summary>
    /// <param name="exitCode">宿主退出码。</param>
    private async Task FinishAsync(int exitCode)
    {
        _ready.TrySetResult(false);
        _startup.Cancel();
        try
        {
            await _instance.StopListeningAsync();
        }
        catch (Exception error)
        {
            exitCode = 1;
            MessageBox.Show(error.Message, "停止监听失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        try
        {
            foreach (var window in Windows.Cast<Window>().ToArray())
                window.Close();
        }
        catch (Exception error)
        {
            exitCode = 1;
            MessageBox.Show(error.Message, "关闭窗口失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        try
        {
            if (_root != null)
            {
                var disposal = _root.DisposeAsync().AsTask();
                while (!disposal.IsCompleted)
                {
                    await Task.WhenAny(disposal, Task.Delay(TimeSpan.FromSeconds(15)));
                    if (!disposal.IsCompleted)
                        MessageBox.Show("宿主服务仍在释放，请继续等待。", "正在退出");
                }
                await disposal;
            }
        }
        catch (Exception error)
        {
            exitCode = 1;
            MessageBox.Show(error.Message, "宿主服务释放失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _context.Unload();
            _startup.Dispose();
            Shutdown(exitCode);
        }
    }

    #endregion
}
