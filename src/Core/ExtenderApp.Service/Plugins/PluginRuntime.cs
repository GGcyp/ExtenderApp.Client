using System.Reflection;
using Autofac;
using Autofac.Extensions.DependencyInjection;
using ExtenderApp.Abstract;
using ExtenderApp.Common.Scopes;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using Microsoft.Extensions.DependencyInjection;
using McpStatusFactory = System.Func<ExtenderApp.Communication.IpcPeer, long, System.Threading.CancellationToken,
    System.Func<System.Threading.CancellationToken, System.Threading.Tasks.ValueTask<ExtenderApp.Contracts.Result<ExtenderApp.Media.Contracts.MediaSessionInfo?>>>>;

namespace ExtenderApp.Services;

/// <summary>
/// 按稳定标识管理单个插件的共享启动任务和本次运行独占的资源。
/// </summary>
internal sealed class PluginRuntime
{
    /// <summary>
    /// 保护运行状态切换和共享任务的发布。
    /// </summary>
    private readonly object _gate = new();

    /// <summary>
    /// 当前启用及运行状态。
    /// </summary>
    private PluginState _state;

    /// <summary>
    /// 所有并发首次请求共同等待的启动任务。
    /// </summary>
    private Task? _startup;

    /// <summary>
    /// 仅由宿主停用或退出操作取消的初始化令牌源。
    /// </summary>
    private CancellationTokenSource? _startupCancellation;

    /// <summary>
    /// 当前正在进行的收尾任务，重复请求共享同一次停止。
    /// </summary>
    private Task? _stopping;

    /// <summary>
    /// 显式停用的决定跨失败重试保留，退出收尾不得改写该决定。
    /// </summary>
    private bool _disableRequested;

    /// <summary>
    /// 当前运行中已受理且尚未交付完毕的短期操作数。
    /// </summary>
    private int _activeOperations;

    /// <summary>
    /// 停止时等待最后一个在途操作退出的信号。
    /// </summary>
    private TaskCompletionSource? _drained;

    /// <summary>
    /// 仅用于通知本次运行的操作结束，不控制生命周期收尾。
    /// </summary>
    private CancellationTokenSource? _runningCancellation;

    /// <summary>
    /// 当前插件的私有程序集加载上下文。
    /// </summary>
    private ScopeLoadContext? _context;

    /// <summary>
    /// 本次运行使用的唯一注册入口。
    /// </summary>
    private IPlugin? _entry;

    /// <summary>
    /// 宿主创建并负责异步释放的插件作用域。
    /// </summary>
    private ILifetimeScope? _scope;

    /// <summary>
    /// 保留作用域首次释放的真实结果，避免已标记释放的容器在重试时掩盖原始失败。
    /// </summary>
    private Task? _scopeDisposal;

    /// <summary>
    /// 本次运行中由插件注册的可选生命周期服务。
    /// </summary>
    private IPluginLifecycle? _lifecycle;

    /// <summary>
    /// 获取发现阶段登记的插件详情。
    /// </summary>
    internal PluginDetails Details { get; }

    /// <summary>
    /// 本次发现时验签确认的发布者与发行清单摘要，开发包没有正式发行身份。
    /// </summary>
    private readonly (string? PublisherId, string? Digest) _signature;

    /// <summary>
    /// 稳定发布者标识，供宿主匹配启停选择。
    /// </summary>
    internal string? PublisherId => _signature.PublisherId;

    /// <summary>
    /// 登记插件，首次请求前不加载程序集或创建作用域。
    /// </summary>
    /// <param name="details">已校验的清单及部署目录。</param>
    /// <param name="signature">发现时核对的发行信息。</param>
    /// <param name="enabled">按已保存选择或发行配置确定的启用状态。</param>
    internal PluginRuntime(PluginDetails details, (string? PublisherId, string? Digest) signature, bool enabled)
    {
        Details = details;
        _signature = signature;
        _state = enabled ? PluginState.Enabled : PluginState.Disabled;
    }

    /// <summary>
    /// 当前插件是否可作为能力调用候选。
    /// </summary>
    internal bool IsAvailable
    {
        get { lock (_gate) return _state is PluginState.Enabled or PluginState.Starting or PluginState.Running; }
    }

    /// <summary>
    /// 当前运行是否接受事件。
    /// </summary>
    internal bool IsRunning
    {
        get { lock (_gate) return _state == PluginState.Running; }
    }

    /// <summary>
    /// 在已登记的操作内解析本次运行的唯一实现。
    /// </summary>
    /// <typeparam name="T">公开业务接口。</typeparam>
    /// <returns>目标插件单例。</returns>
    internal T Resolve<T>() where T : class => _scope!.Resolve<T>();

    #region 按需启动

    /// <summary>
    /// 复用已运行的实例或等待同一次启动。调用方取消仅结束自己的等待。
    /// </summary>
    /// <param name="root">宿主根作用域。</param>
    /// <param name="cancellationToken">当前请求的取消令牌。</param>
    /// <returns>插件完成启动或当前请求取消时结束的任务。</returns>
    internal Task LoadAsync(ILifetimeScope root, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task startup;
        lock (_gate)
        {
            switch (_state)
            {
                case PluginState.Running:
                    return Task.CompletedTask;
                case PluginState.Starting:
                    startup = _startup!;
                    break;
                case PluginState.Enabled:
                    if (_activeOperations != 0)
                        throw new InvalidOperationException($"插件 {Details.Id} 正在处理备份资料，请稍后启动。");
                    _state = PluginState.Starting;
                    var cancellation = _startupCancellation = new CancellationTokenSource();
                    startup = _startup = Task.Run(() => CallContext.RunDetachedAsync(
                        () => new ValueTask(StartAsync(root, cancellation.Token))).AsTask());
                    break;
                default:
                    throw new InvalidOperationException($"插件 {Details.Id} 当前状态为 {_state}，无法启动。");
            }
        }
        return startup.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// 创建入口和单层作用域，等待生命周期服务启动成功后才允许使用插件。
    /// </summary>
    /// <param name="root">宿主根作用域。</param>
    /// <param name="token">宿主发起的初始化取消令牌。</param>
    /// <returns>包括失败清理在内的共享启动任务。</returns>
    private async Task StartAsync(ILifetimeScope root, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (PluginSignature.Verify(Details, null, token) != _signature)
                throw new InvalidDataException("插件包在发现后已更换，请重新启动宿主。");
            var path = Path.Combine(Details.PluginFolderPath, Details.StartupDll!);
            _context = new ScopeLoadContext(path, Details.PackPath ?? ProgramDirectory.PACKNAME);
            var assembly = _context.LoadFromAssemblyPath(path);
            _entry = CreateEntry(assembly);

            var services = new ServiceCollection();
            _entry.AddService(services);
            bool hasLifecycle = ValidateRegistrations(services);
            var host = root.Resolve<PluginService>();
            host.ValidateBindings(Details, services, _entry.GetType());
            _runningCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var session = host.Authorization.BeginSession(CallerType.Plugin, Details.Id, _runningCancellation.Token);
            var capabilities = new CapabilityService(host, Details.Id, session);
            var events = host.Events.Bind(this, session);
            services.AddSingleton<ICapabilityService>(capabilities);
            if (Details.Id == "extenderapp.assistant" && PluginSignature.IsOfficial(PublisherId))
                services.AddSingleton<Func<CancellationToken, ICapabilityService>>(
                    conversation => host.BeginAssistantConversation(session.Ended, conversation));
            else
                services.AddSingleton<Func<CancellationToken, ICapabilityService>>(
                    (CancellationToken _) => throw new UnauthorizedAccessException("仅官方助手可创建对话身份。"));
            if (Details.Id == "extenderapp.nodes" && PluginSignature.IsOfficial(PublisherId))
                services.AddSingleton<Func<Guid, string, ICapabilityService?>>(
                    (node, provider) => session.Ended.IsCancellationRequested ? null : host.GetNodeScope(node, provider));
            else
                services.AddSingleton<Func<Guid, string, ICapabilityService?>>((_, _) => null);
            if (Details.Id == "extenderapp.mcp" && PluginSignature.IsOfficial(PublisherId))
                services.AddSingleton<McpStatusFactory>((peer, start, disconnected) =>
                    host.BindMcpStatus(session.Ended, peer, start, disconnected));
            services.AddSingleton<IPluginEventBus>(events);
            services.AddSingleton<IDesktopPluginEventBus>(events);
            services.AddSingleton<IPluginContext>(new PluginContext(Details, capabilities, events));
            services.AddSingleton<IHistoryQueryService>(new HistoryQueryService(capabilities));
            services.AddSingleton<IHistoryPrivacyService>(_ => throw new UnauthorizedAccessException("历史管理仅供宿主用户使用。"));
            services.AddSingleton<IAuthorizationService>(_ => throw new UnauthorizedAccessException("授权管理仅供宿主用户使用。"));
            services.AddSingleton<IHostLifecycleService>(_ => throw new UnauthorizedAccessException("宿主入口不向插件提供。"));
            services.AddSingleton<IBackupService>(_ => throw new UnauthorizedAccessException("资料备份仅供宿主用户使用。"));
            services.AddSingleton<IPluginService>(_ => throw new UnauthorizedAccessException("插件管理仅供宿主用户使用。"));
            services.AddSingleton<IEnumerable<IHistoryQueryService>>(_ => throw new UnauthorizedAccessException("插件只能使用本次运行的历史查询入口。"));
            // 以插件标识标记作用域，使 Populate 导入的单例限定在本次插件运行内。
            token.ThrowIfCancellationRequested();
            _scope = root.BeginLifetimeScope(Details.Id, builder =>
            {
                // 页面模型由导航关闭流程释放，避免插件容器持续持有历次页面的可释放对象。
                foreach (var service in services.Where(IsPageService))
                {
                    if (service.ImplementationFactory is { } factory)
                        builder.Register(context => factory(context.Resolve<IServiceProvider>()))
                            .As(service.ServiceType).ExternallyOwned();
                    else
                        builder.RegisterType(service.ImplementationType!).As(service.ServiceType).ExternallyOwned();
                }
                builder.Populate(services.Where(service => !IsPageService(service)), Details.Id);
                PluginDataStorage.Register(builder, Details.Id, _entry);
            });
            _lifecycle = hasLifecycle ? _scope.Resolve<IPluginLifecycle>() : null;
            if (_lifecycle != null)
                await _lifecycle.StartAsync(token).ConfigureAwait(false);

            lock (_gate)
            {
                if (_state == PluginState.Starting)
                {
                    FinishStartup(PluginState.Running);
                    return;
                }
            }
        }
        catch (Exception startupError)
        {
            _lifecycle = null;
            try
            {
                if (_runningCancellation != null)
                {
                    await _runningCancellation.CancelAsync().ConfigureAwait(false);
                    _runningCancellation.Dispose();
                    _runningCancellation = null;
                }
                await ReleaseAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                lock (_gate)
                {
                    if (_state == PluginState.Starting)
                        FinishStartup(PluginState.StopFailed);
                }
                throw new AggregateException($"插件 {Details.Id} 启动和清理均失败。", startupError, cleanupError);
            }

            lock (_gate)
            {
                if (_state == PluginState.Starting)
                    FinishStartup(PluginState.Enabled);
            }
            throw;
        }

        // 启动已完成但停用请求先到，资源交由停止任务按生命周期顺序清理。
        throw new OperationCanceledException(token);
    }

    /// <summary>
    /// 在状态锁内解除已结束的初始化任务及令牌源引用。
    /// </summary>
    /// <param name="state">初始化结束后的状态。</param>
    private void FinishStartup(PluginState state)
    {
        _startupCancellation?.Dispose();
        _startupCancellation = null;
        _startup = null;
        _state = state;
    }

    /// <summary>
    /// 核对生命周期及退出检查服务的唯一性和页面专属服务的所有权。
    /// </summary>
    /// <param name="services">本次插件入口提交的服务集合。</param>
    /// <returns>插件是否提供独立的生命周期服务。</returns>
    private static bool ValidateRegistrations(IServiceCollection services)
    {
        bool hasLifecycle = false;
        bool hasExitGuard = false;
        foreach (var descriptor in services)
        {
            var service = descriptor.ServiceType;
            if (service == typeof(IPluginContext) || service == typeof(ICapabilityService) ||
                service == typeof(IPluginEventBus) || service == typeof(IDesktopPluginEventBus) ||
                service == typeof(IPluginDataStorage) || service == typeof(IDataSerializationService) ||
                service == typeof(IPrivacyContext) || service == typeof(IHistoryQueryService) ||
                service == typeof(IHistoryPrivacyService) || service == typeof(IAuthorizationService) ||
                service == typeof(IHostLifecycleService) || service == typeof(IBackupService) ||
                service == typeof(IPluginService) || service == typeof(Func<Guid, string, ICapabilityService>) ||
                service == typeof(Func<CancellationToken, ICapabilityService>) || service == typeof(McpStatusFactory))
                throw new InvalidOperationException($"插件不得覆盖宿主提供的服务：{service.Name}。");
            if (descriptor.ServiceType == typeof(IPluginLifecycle))
            {
                if (hasLifecycle || descriptor.IsKeyedService || descriptor.Lifetime != ServiceLifetime.Singleton)
                    throw new InvalidOperationException("插件只能注册一个不带键的单例生命周期服务。");
                hasLifecycle = true;
            }
            if (descriptor.ServiceType == typeof(IPluginExitGuard))
            {
                if (hasExitGuard || descriptor.IsKeyedService || descriptor.Lifetime != ServiceLifetime.Singleton)
                    throw new InvalidOperationException("插件只能注册一个不带键的单例退出检查服务。");
                hasExitGuard = true;
            }
            if (IsPageService(descriptor) && descriptor.Lifetime != ServiceLifetime.Transient)
                throw new InvalidOperationException($"插件页面及页面模型必须注册为瞬态服务：{descriptor.ServiceType.Name}。");
        }
        return hasLifecycle;
    }

    /// <summary>
    /// 判断是否为页面关闭流程独立管理的视图或页面模型。
    /// </summary>
    /// <param name="descriptor">插件声明的服务注册。</param>
    /// <returns>由页面生命周期管理时返回真。</returns>
    private static bool IsPageService(ServiceDescriptor descriptor) =>
        !descriptor.IsKeyedService &&
        (typeof(IViewModel).IsAssignableFrom(descriptor.ServiceType) || typeof(IView).IsAssignableFrom(descriptor.ServiceType));

    /// <summary>
    /// 创建与构建清单时识别规则一致的唯一插件入口。
    /// </summary>
    /// <param name="assembly">当前插件的入口程序集。</param>
    /// <returns>当前运行的注册入口。</returns>
    private static IPlugin CreateEntry(Assembly assembly)
    {
        var type = assembly.GetTypes().Single(t =>
            t.IsClass && !t.IsAbstract && !t.ContainsGenericParameters && typeof(IPlugin).IsAssignableFrom(t));
        return (IPlugin)Activator.CreateInstance(type)!;
    }

    #endregion

    #region 在途操作

    /// <summary>
    /// 读取声明时复用运行中的插件。恢复必须独占尚未启动的插件，避免已有业务状态与恢复内容冲突。
    /// </summary>
    /// <param name="root">宿主根作用域。</param>
    /// <param name="restore">是否执行恢复预览或提交。</param>
    /// <param name="work">在当前插件作用域有效期内完成的操作。</param>
    /// <param name="token">用户取消令牌。</param>
    /// <returns>处理及释放临时资源的任务。</returns>
    internal async Task WithBackupAsync(ILifetimeScope root, bool restore,
        Func<IPluginBackup, PluginDataStorage, CancellationToken, Task> work, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        bool idle;
        CancellationToken stopping;
        lock (_gate)
        {
            idle = _state == PluginState.Enabled && _activeOperations == 0;
            if (!idle && (restore || _state != PluginState.Running))
                throw new InvalidOperationException($"请在插件 {Details.Id} 已启用且尚未运行时处理恢复。");
            if (idle)
                _runningCancellation = new CancellationTokenSource();
            stopping = _runningCancellation!.Token;
            _activeOperations++;
        }
        try
        {
            // 先离开宿主登记锁，避免在锁内加载程序集或调用插件。
            await Task.Yield();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stopping);
            linked.Token.ThrowIfCancellationRequested();
            if (!idle)
            {
                if (_entry is IPluginBackup active)
                    await work(active, (PluginDataStorage)Resolve<IPluginDataStorage>(), linked.Token).ConfigureAwait(false);
                return;
            }

            if (PluginSignature.Verify(Details, null, linked.Token) != _signature)
                throw new InvalidDataException("插件包在发现后已更换，请重新启动宿主。");
            string path = Path.Combine(Details.PluginFolderPath, Details.StartupDll!);
            var context = new ScopeLoadContext(path, Details.PackPath ?? ProgramDirectory.PACKNAME);
            try
            {
                var entry = CreateEntry(context.LoadFromAssemblyPath(path));
                try
                {
                    if (entry is not IPluginBackup declaration)
                    {
                        if (restore)
                            throw new InvalidOperationException("插件未声明可恢复的资料。");
                        return;
                    }
                    // 只构建资料服务，不创建业务对象、页面、任务或运行会话。
                    await using var scope = root.BeginLifetimeScope(Details.Id, builder =>
                        PluginDataStorage.Register(builder, Details.Id, entry));
                    await work(declaration, (PluginDataStorage)scope.Resolve<IPluginDataStorage>(), linked.Token)
                        .ConfigureAwait(false);
                }
                finally
                {
                    if (entry is IAsyncDisposable asyncEntry)
                        await asyncEntry.DisposeAsync().ConfigureAwait(false);
                    else if (entry is IDisposable disposable)
                        disposable.Dispose();
                }
            }
            finally
            {
                context.Unload();
            }
        }
        finally
        {
            lock (_gate)
            {
                if (idle && _state == PluginState.Enabled)
                {
                    _runningCancellation!.Dispose();
                    _runningCancellation = null;
                }
                if (--_activeOperations == 0)
                    _drained?.TrySetResult();
            }
        }
    }

    /// <summary>
    /// 在插件允许接收请求时登记短期操作，调用者必须在结束时解除登记。
    /// </summary>
    /// <returns>本次运行停止时取消的令牌。</returns>
    internal CancellationToken EnterOperation()
    {
        lock (_gate)
        {
            if (_state != PluginState.Running)
                throw new OperationCanceledException($"插件 {Details.Id} 当前不接受请求。");
            _activeOperations++;
            return _runningCancellation!.Token;
        }
    }

    /// <summary>
    /// 解除在途登记，最后一个操作退出时唤醒正在等待的停止流程。
    /// </summary>
    internal void LeaveOperation()
    {
        lock (_gate)
        {
            if (--_activeOperations == 0)
                _drained?.TrySetResult();
        }
    }

    /// <summary>
    /// 在停止与页面交付之间确定先后顺序，锁内仅更新宿主页面引用。
    /// </summary>
    /// <param name="publish">仅写入导航字段的委托，复用当前页时为空。</param>
    /// <returns>本次页面请求是否仍可交付。</returns>
    internal bool TryPublishPage(Action? publish)
    {
        lock (_gate)
        {
            if (_state != PluginState.Running)
                return false;
            publish?.Invoke();
            return true;
        }
    }

    /// <summary>
    /// 从已就绪的插件作用域解析启动页，由导航服务在界面线程调用。
    /// </summary>
    /// <param name="resolver">宿主提供的页面入口解析器。</param>
    /// <returns>插件启动页，无页面入口时返回空引用。</returns>
    internal IView? CreateStartupView(IPluginViewResolver resolver)
    {
        ILifetimeScope scope;
        IPlugin entry;
        lock (_gate)
        {
            if (_state != PluginState.Running)
                throw new OperationCanceledException($"插件 {Details.Id} 已停止接收页面请求。");
            scope = _scope!;
            entry = _entry!;
        }

        var viewType = resolver.GetStartupViewType(entry);
        return viewType == null ? null : (IView)scope.Resolve(viewType);
    }

    #endregion

    #region 启用与停止

    /// <summary>
    /// 仅对已运行的插件检查退出影响，检查期间保留当前作用域。
    /// </summary>
    /// <param name="cancellationToken">本次退出检查的取消信号。</param>
    /// <returns>绑定实际插件标识的提示，没有提示时为空。</returns>
    internal async Task<PluginExitCheckResult?> CheckExitAsync(CancellationToken cancellationToken)
    {
        CancellationToken running;
        lock (_gate)
        {
            if (_state != PluginState.Running)
                return null;
            _activeOperations++;
            running = _runningCancellation!.Token;
        }
        try
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, running);
            lifetime.Token.ThrowIfCancellationRequested();
            var guard = _scope!.ResolveOptional<IPluginExitGuard>();
            if (guard == null)
                return null;
            var result = await guard.CheckExitAsync(lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(result.ActiveTasks) && string.IsNullOrWhiteSpace(result.UnsavedChanges)
                && string.IsNullOrWhiteSpace(result.Impact))
                return null;
            return result with { PluginId = Details.Id };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"插件 {Details.Id} 退出检查失败：{error.Message}", error);
        }
        finally
        {
            LeaveOperation();
        }
    }

    /// <summary>
    /// 按当前运行状态说明插件停止和保存进度。
    /// </summary>
    /// <param name="checks">本次退出前取得的影响说明。</param>
    /// <returns>当前插件的收尾状态说明。</returns>
    internal string GetShutdownStatus(IReadOnlyList<PluginExitCheckResult>? checks)
    {
        lock (_gate)
        {
            var status = _state switch
            {
                PluginState.Starting => "正在启动",
                PluginState.Running => "仍在运行",
                PluginState.Stopping => "正在停止",
                PluginState.StopFailed when _lifecycle != null => "停止或保存未完成",
                PluginState.StopFailed => "清理未完成",
                _ => "已停止或未运行"
            };
            if (_state == PluginState.StopFailed && _lifecycle != null && checks != null)
            {
                var changes = checks.FirstOrDefault(item => item.PluginId == Details.Id)?.UnsavedChanges;
                if (!string.IsNullOrWhiteSpace(changes))
                    status += $"，未能确认保存：{changes}";
            }
            return $"{Details.Id}：{status}";
        }
    }

    /// <summary>
    /// 在持久化启用选择前确认上一轮停止已经完成。
    /// </summary>
    internal void CheckCanEnable()
    {
        lock (_gate)
            if (_state is PluginState.Stopping or PluginState.StopFailed)
                throw new InvalidOperationException($"插件 {Details.Id} 尚未完成停止，请先重试停用。");
    }

    /// <summary>
    /// 恢复按需启动资格，停止未完成时不得覆盖存活的资源。
    /// </summary>
    internal void Enable()
    {
        lock (_gate)
        {
            if (_state == PluginState.Disabled)
                _state = PluginState.Enabled;
        }
    }

    /// <summary>
    /// 停止接收请求，在独立于当前调用身份和事件投递链的环境中收尾，重复调用共享同一个停止任务。
    /// </summary>
    /// <param name="root">宿主根作用域，用于定位导航服务。</param>
    /// <param name="disable">显式停用时为真，退出收尾时保留原启用资格。</param>
    /// <param name="started">仅本次请求启动新的共享收尾任务时返回真。</param>
    /// <returns>本次收尾任务。</returns>
    internal Task StopAsync(ILifetimeScope root, bool disable, out bool started)
    {
        started = false;
        lock (_gate)
        {
            if (_state == PluginState.Disabled)
                return Task.CompletedTask;
            if (_state == PluginState.Enabled && _activeOperations == 0)
            {
                if (disable)
                    _state = PluginState.Disabled;
                return Task.CompletedTask;
            }

            _disableRequested |= disable;
            if (_state == PluginState.Stopping)
                return _stopping!;

            _state = PluginState.Stopping;
            if (_activeOperations != 0)
                _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            started = true;
            return _stopping = PluginEventBus.RunDetachedAsync(() => Task.Run(() =>
                CallContext.RunDetachedAsync(() => new ValueTask(StopCoreAsync(root))).AsTask()));
        }
    }

    /// <summary>
    /// 等待初始化结束，依次完成业务停止、页面关闭、资料读写收尾及释放；失败保留尚未完成的阶段。
    /// </summary>
    /// <param name="root">宿主根作用域。</param>
    /// <returns>收尾任务。</returns>
    private async Task StopCoreAsync(ILifetimeScope root)
    {
        try
        {
            if (_startup != null)
            {
                var cancellation = _startupCancellation!.CancelAsync();
                try
                {
                    // 即使取消回调失败，也要等插件初始化退出后才可重试释放。
                    await Task.WhenAll(cancellation, _startup);
                }
                catch (OperationCanceledException) when (_startupCancellation.IsCancellationRequested && cancellation.IsCompletedSuccessfully)
                {
                    // 停用主动取消初始化；已完成启动的资源仍需进入下方收尾流程。
                }
                catch (Exception) when (_context == null && cancellation.IsCompletedSuccessfully)
                {
                    // 启动调用方接收初始化错误，此处仅等待已成功的资源回收。
                }
                finally
                {
                    lock (_gate)
                        FinishStartup(PluginState.Stopping);
                }
            }

            if (_runningCancellation != null)
            {
                var cancellation = _runningCancellation.CancelAsync();
                try
                {
                    await Task.WhenAll(cancellation, _drained?.Task ?? Task.CompletedTask);
                }
                finally
                {
                    _drained = null;
                    _runningCancellation.Dispose();
                    _runningCancellation = null;
                }
            }

            if (_lifecycle != null)
            {
                await _lifecycle.StopAsync(CancellationToken.None);
                _lifecycle = null;
            }
            if (_scope != null && _scopeDisposal == null)
            {
                await root.Resolve<INavigationService>().ClosePageAsync(Details.Id);
                await root.Resolve<DataFileStorage>().DrainAsync(Details.Id);
            }
            await ReleaseAsync();
            lock (_gate)
            {
                _state = _disableRequested ? PluginState.Disabled : PluginState.Enabled;
                _disableRequested = false;
                _stopping = null;
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                _state = PluginState.StopFailed;
                _stopping = null;
            }
            throw new InvalidOperationException($"插件 {Details.Id} 停止未完成：{error.Message}", error);
        }
    }

    /// <summary>
    /// 异步释放作用域和宿主自行创建的入口，最后解除加载上下文引用。
    /// </summary>
    /// <returns>表示本次运行资源清理的任务。</returns>
    private async ValueTask ReleaseAsync()
    {
        if (_scope != null)
        {
            _scopeDisposal ??= DisposeScopeAsync(_scope);
            await _scopeDisposal.ConfigureAwait(false);
            _scopeDisposal = null;
            _scope = null;
            _lifecycle = null;
        }
        if (_entry is IAsyncDisposable asyncEntry)
            await asyncEntry.DisposeAsync().ConfigureAwait(false);
        else if (_entry is IDisposable entry)
            entry.Dispose();
        _entry = null;
        _context?.Unload();
        _context = null;
    }

    /// <summary>
    /// 将作用域释放时同步抛出的异常和异步失败一并保留在首次释放任务中。
    /// </summary>
    /// <param name="scope">本次运行的插件作用域。</param>
    /// <returns>记录作用域实际释放结果的任务。</returns>
    private static async Task DisposeScopeAsync(ILifetimeScope scope) =>
        await scope.DisposeAsync().ConfigureAwait(false);

    #endregion
}
