using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.Authentication;
using System.Security.Principal;
using ExtenderApp.Communication;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using McpStatusFactory = System.Func<ExtenderApp.Communication.IpcPeer, long, System.Threading.CancellationToken,
    System.Func<System.Threading.CancellationToken, System.Threading.Tasks.ValueTask<ExtenderApp.Contracts.Result<ExtenderApp.Media.Contracts.MediaSessionInfo?>>>>;

namespace ExtenderApp.Mcp;

/// <summary>
/// 本机 MCP 插件入口。启用插件不自动开放管道。
/// </summary>
internal sealed class McpStartup : IPlugin, IPluginView
{
    public Type StartType => typeof(McpView);

    /// <summary>
    /// 页面只管理绑定，监听随运行作用域停止。
    /// </summary>
    /// <param name="services">本次插件运行的服务集合。</param>
    public void AddService(IServiceCollection services)
    {
        services.AddSingleton<McpServer>();
        services.AddSingleton<IPluginLifecycle>(provider => provider.GetRequiredService<McpServer>());
        services.AddTransient<McpView>();
    }
}

/// <summary>
/// 绑定用户确认的一个本机进程，每次接入重新核对管道对端并创建独立权限会话。
/// </summary>
/// <param name="logger">用于记录脱敏的本机接入拒绝原因。</param>
/// <param name="factory">仅已验签官方插件可用的宿主查询工厂。</param>
internal sealed class McpServer(ILogger<McpServer> logger, McpStatusFactory? factory = null) : IPluginLifecycle, INotifyPropertyChanged
{
    /// <summary>
    /// 串行化页面绑定和插件停止。
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// 当前监听和已接入连接共同的终止信号。
    /// </summary>
    private CancellationTokenSource? _binding;

    /// <summary>
    /// 等待当前监听与连接完整结束。
    /// </summary>
    private Task _worker = Task.CompletedTask;

    /// <summary>
    /// 停用后阻止仍在关闭中的页面重新开放管道。
    /// </summary>
    private bool _stopping;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? Endpoint { get; private set; }

    public string Status { get; private set; } = factory == null
        ? "宿主未授予官方 MCP 入口，无法监听。" : "尚未绑定客户端。";

    #region 用户绑定

    /// <summary>
    /// 启动阶段保持关闭，等待用户明确选择进程。
    /// </summary>
    /// <param name="cancellationToken">宿主启动取消信号。</param>
    /// <returns>启动完成任务。</returns>
    public ValueTask StartAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// 接管用户已核对的进程对象，并维持句柄直到进程退出或用户解除绑定。
    /// </summary>
    /// <param name="process">已打开句柄且经用户确认的客户端进程。</param>
    public void Bind(Process process)
    {
        lock (_gate)
        {
            if (factory == null || _stopping)
                throw new InvalidOperationException("宿主未开放 MCP 调用。");
            if (!_worker.IsCompleted)
                throw new InvalidOperationException("请先解除当前绑定。");
            if (process.Id == Environment.ProcessId || process.HasExited)
                throw new InvalidOperationException("请选择仍在运行的外部客户端。");
            var name = $"ExtenderApp.Mcp.{Guid.NewGuid():N}";
            var source = _binding = new CancellationTokenSource();
            _worker = Task.Run(() => RunAsync(process, name, source));
        }
    }

    /// <summary>
    /// 撤销本次进程绑定，等待管道及调用会话结束。
    /// </summary>
    /// <returns>连接和监听清理任务。</returns>
    public Task UnbindAsync()
    {
        lock (_gate)
        {
            _binding?.Cancel();
            return _worker;
        }
    }

    /// <summary>
    /// 拒绝重新绑定并关闭所有监听和连接。
    /// </summary>
    /// <param name="cancellationToken">宿主等待取消信号。</param>
    /// <returns>停止任务。</returns>
    public ValueTask StopAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
            _stopping = true;
        return new ValueTask(UnbindAsync());
    }

    #endregion

    #region 本机认证

    /// <summary>
    /// 通过管道访问控制限定本机同账户，再逐次核实绑定进程。拒绝和断线均不沿用上次的授权会话。
    /// </summary>
    /// <param name="process">用户选定的客户端。</param>
    /// <param name="name">本次绑定的随机管道名。</param>
    /// <param name="source">绑定撤销信号。</param>
    /// <returns>绑定失效并完成清理的任务。</returns>
    private async Task RunAsync(Process process, string name, CancellationTokenSource source)
    {
        string reason = "已解除绑定。";
        try
        {
            var token = source.Token;
            var start = process.StartTime.ToUniversalTime().Ticks;
            string client = $"{process.ProcessName} · PID {process.Id}";
            process.Exited += (_, _) =>
            {
                lock (_gate)
                    if (_binding == source)
                        source.Cancel();
            };
            process.EnableRaisingEvents = true;
            if (process.HasExited)
                return;
            var options = new TransportOptions
            {
                ConnectTimeout = Timeout.InfiniteTimeSpan,
                Admit = origin =>
                {
                    if (origin.Process is { } peer && peer.ProcessId == process.Id && !process.HasExited)
                        return true;
                    logger.LogWarning("拒绝未绑定的本机 MCP 来源进程 {ProcessId}。", origin.Process?.ProcessId);
                    return false;
                },
                AuthenticationFailed = (origin, error) => logger.LogWarning(
                    "拒绝本机 MCP 连接，来源进程 {ProcessId}，认证错误 {ErrorType}。", origin.Process?.ProcessId, error.GetType().Name)
            };
            // 显式指定宿主自己的 SID，使 Shared 为每个管道实例拒绝网络登录且不引入其他账户。
            using var identity = WindowsIdentity.GetCurrent();
            var sid = identity.User?.Value ?? throw new AuthenticationException("无法确定当前 Windows 账户。");
            using var listener = TransportListener.ListenIpc(name, (stream, peer, cancellation) =>
            {
                cancellation.ThrowIfCancellationRequested();
                return ValueTask.FromResult(stream is NamedPipeServerStream && peer.ProcessId == process.Id &&
                    !process.HasExited && process.StartTime.ToUniversalTime().Ticks == start);
            }, new IpcAccess { WindowsPeerSid = sid });
            Endpoint = $@"\\.\pipe\{name}";
            PropertyChanged?.Invoke(this, new(nameof(Endpoint)));
            while (!token.IsCancellationRequested)
            {
                SetStatus($"等待 {client} 接入。");
                AuthenticatedTransport transport;
                try
                {
                    transport = await listener.AcceptAuthenticatedAsync(options, token);
                }
                catch (AuthenticationException)
                {
                    continue;
                }
                catch (TimeoutException)
                {
                    continue;
                }
                await using (var connection = transport.Stream)
                using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    if (transport.Source.Process is not { } peer || process.HasExited)
                        continue;
                    try
                    {
                        var query = factory!(peer, start, lifetime.Token);
                        SetStatus($"已连接 {client}，仅开放播放状态查询。");
                        await McpProtocol.RunAsync(connection, query, lifetime);
                    }
                    catch (IOException)
                    {
                        // 客户端断开或消息超限，本轮连接和授权一并结束。
                    }
                    catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                    finally
                    {
                        await lifetime.CancelAsync();
                    }
                }
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception error)
        {
            reason = $"监听已关闭。{error.Message}";
        }
        finally
        {
            lock (_gate)
                _binding = null;
            source.Dispose();
            process.Dispose();
            Endpoint = null;
            PropertyChanged?.Invoke(this, new(nameof(Endpoint)));
            SetStatus(reason);
        }
    }

    /// <summary>
    /// 通知当前页面刷新绑定状态。
    /// </summary>
    /// <param name="status">当前监听和连接说明。</param>
    private void SetStatus(string status)
    {
        Status = status;
        PropertyChanged?.Invoke(this, new(nameof(Status)));
    }

    #endregion
}
