using System.Reflection;
using System.Diagnostics;
using ExtenderApp.Communication;
using ExtenderApp.Media.Contracts;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ExtenderApp.Services;

/// <summary>
/// 管理宿主登记的公开契约及其提供者选择。
/// </summary>
internal partial class PluginService
{
    /// <summary>
    /// 契约程序集登记的代理工厂和操作声明。
    /// </summary>
    private readonly Dictionary<Type, (Delegate Create, PluginCapabilityInfo[] Operations)> _bindings = new();

    /// <summary>
    /// 宿主用户会话的结束信号。
    /// </summary>
    private readonly CancellationTokenSource _hostLifetime = new();

    /// <summary>
    /// 多个提供者同时可用时的用户选择入口。
    /// </summary>
    private readonly IAuthorizationPrompt _prompt;

    /// <summary>
    /// 记录调度失败的宿主日志。
    /// </summary>
    internal ILogger<IPluginService> Logger { get; }

    /// <summary>
    /// 宿主统一授权服务。
    /// </summary>
    internal AuthorizationService Authorization { get; }

    /// <summary>
    /// 宿主用户调用入口。
    /// </summary>
    internal CapabilityService UserCapabilities { get; }

    /// <summary>
    /// 当前宿主的事件总线。
    /// </summary>
    internal PluginEventBus Events { get; }

    #region 契约登记

    /// <summary>
    /// 复核官方 MCP 插件认证的本机进程，为当前连接建立独立调用会话，只返回播放状态入口。
    /// </summary>
    /// <param name="running">本次插件运行结束信号。</param>
    /// <param name="peer">同用户管道交付的操作系统对端。</param>
    /// <param name="start">用户绑定时记录的进程启动时间，采用 UTC 时钟刻度。</param>
    /// <param name="disconnected">连接断开、进程退出或用户解除绑定的信号。</param>
    /// <returns>逐次授权的无参数状态查询代理。</returns>
    internal Func<CancellationToken, ValueTask<Result<MediaSessionInfo?>>> BindMcpStatus(
        CancellationToken running, IpcPeer peer, long start, CancellationToken disconnected)
    {
        const string source = "extenderapp.mcp";
        running.ThrowIfCancellationRequested();
        disconnected.ThrowIfCancellationRequested();
        if (!disconnected.CanBeCanceled || peer.ProcessId <= 0 || peer.ProcessId == Environment.ProcessId ||
            !_plugins.TryGetValue(source, out var runtime) || !runtime.IsRunning || IsShuttingDown ||
            !PluginSignature.IsOfficial(runtime.PublisherId))
            throw new UnauthorizedAccessException("MCP 调用来源不可用。");
        using var process = Process.GetProcessById(peer.ProcessId);
        if (process.StartTime.ToUniversalTime().Ticks != start || process.HasExited)
            throw new UnauthorizedAccessException("MCP 客户端进程已更换。");
        var caller = $"{process.ProcessName} · PID {peer.ProcessId} · {start}";
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(running, disconnected);
        var token = lifetime.Token;
        token.UnsafeRegister(static value => ((CancellationTokenSource)value!).Dispose(), lifetime);
        var session = Authorization.BeginSession(CallerType.ExternalAgent, caller, token);
        return new CapabilityService(this, source, session).Get<IMediaPlayer>().GetStatusAsync;
    }

    /// <summary>
    /// 为宿主已启动的内置助手绑定独立对话身份，结束后回收该会话的全部许可。
    /// </summary>
    /// <param name="running">助手本次运行结束信号。</param>
    /// <param name="conversationEnded">对话结束时触发的取消信号。</param>
    /// <returns>只供本次助手对话使用的能力入口。</returns>
    internal ICapabilityService BeginAssistantConversation(CancellationToken running, CancellationToken conversationEnded)
    {
        const string assistant = "extenderapp.assistant";
        lock (_plugins)
        {
            running.ThrowIfCancellationRequested();
            if (!conversationEnded.CanBeCanceled)
                throw new ArgumentException("助手对话必须提供结束信号。", nameof(conversationEnded));
            conversationEnded.ThrowIfCancellationRequested();
            if (_shutdown != null || !_plugins.TryGetValue(assistant, out var runtime) ||
                !PluginSignature.IsOfficial(runtime.PublisherId) || !runtime.IsRunning)
                throw new InvalidOperationException("内置助手尚未运行。");
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(running, conversationEnded);
            var token = lifetime.Token;
            token.UnsafeRegister(static source => ((CancellationTokenSource)source!).Dispose(), lifetime);
            return new CapabilityService(this, assistant,
                Authorization.BeginSession(CallerType.Assistant, assistant, token));
        }
    }

    /// <summary>
    /// 登记契约程序集生成的操作与代理工厂。
    /// </summary>
    /// <typeparam name="TContract">公开接口。</typeparam>
    /// <param name="create">代理创建入口。</param>
    /// <param name="operations">操作声明。</param>
    void IPluginBindingRegistry.Register<TContract>(Func<ICapabilityDispatcher, string?, TContract> create,
        params PluginCapabilityInfo[] operations)
    {
        if (UserCapabilities != null)
            throw new InvalidOperationException("宿主已完成契约登记。");
        if (operations.Length == 0 || operations.Any(item => item.ContractId != operations[0].ContractId))
            throw new InvalidOperationException($"契约 {typeof(TContract)} 的操作登记不完整。");
        foreach (var binding in _bindings.Values)
        {
            if (binding.Operations[0].ContractId == operations[0].ContractId)
                throw new InvalidOperationException($"契约标识重复登记：{operations[0].ContractId}。");
            foreach (var operation in operations)
                if (binding.Operations.Any(item => item.Id == operation.Id))
                    throw new InvalidOperationException($"跨契约操作标识重复：{operation.Id}。");
        }
        _bindings.Add(typeof(TContract), (create, operations));
    }

    /// <summary>
    /// 创建契约程序集提供的代理。
    /// </summary>
    /// <typeparam name="T">业务接口。</typeparam>
    /// <param name="dispatcher">当前调用入口。</param>
    /// <param name="pluginId">指定的插件标识。</param>
    /// <returns>接口代理。</returns>
    internal T CreateProxy<T>(ICapabilityDispatcher dispatcher, string? pluginId) where T : class =>
        ((Func<ICapabilityDispatcher, string?, T>)_bindings[typeof(T)].Create)(dispatcher, pluginId);

    /// <summary>
    /// 获取历史类别对应的查询操作。
    /// </summary>
    /// <param name="category">历史类别。</param>
    /// <returns>生成的查询声明。</returns>
    internal PluginCapabilityInfo HistoryOperation(HistoryCategory category) => _bindings[category switch
    {
        HistoryCategory.Browse => typeof(IBrowseHistoryProvider),
        HistoryCategory.Watch => typeof(IWatchHistoryProvider),
        HistoryCategory.Download => typeof(IDownloadHistoryProvider),
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    }].Operations.Single();

    /// <summary>
    /// 核对入口声明、发行清单与插件提交的单例实现。
    /// </summary>
    /// <param name="details">已发现的插件。</param>
    /// <param name="services">插件注册项。</param>
    /// <param name="entry">入口类型。</param>
    internal void ValidateBindings(PluginDetails details, IServiceCollection services, Type entry)
    {
        var declared = entry.GetCustomAttributes<PluginProviderAttribute>().Select(item => item.ContractType).ToArray();
        int count = 0;
        foreach (var (type, binding) in _bindings)
        {
            var implementations = services.Where(item => item.ServiceType == type).ToArray();
            if (!declared.Contains(type) && implementations.Length == 0)
                continue;
            if (declared.Count(item => item == type) != 1 ||
                implementations is not [{ IsKeyedService: false, Lifetime: ServiceLifetime.Singleton }])
                throw new InvalidOperationException($"插件 {details.Id} 必须声明并注册唯一的无键单例 {type}。");

            foreach (var operation in binding.Operations)
            {
                if (!details.Capabilities.Any(item => item.Matches(operation)))
                    throw new InvalidOperationException($"插件 {details.Id} 清单与操作 {operation.Id} 不匹配。");
                count++;
            }
        }
        if (count != details.Capabilities.Count || declared.Any(type => !_bindings.ContainsKey(type)))
            throw new InvalidOperationException($"插件 {details.Id} 存在未绑定的公开契约或操作。");
    }

    #endregion

    #region 提供者选择

    /// <summary>
    /// 在满足当前契约的候选中定向选择提供者。
    /// </summary>
    /// <param name="operation">生成的操作声明。</param>
    /// <param name="specified">原归属或本次指定的插件。</param>
    /// <param name="token">请求取消信号。</param>
    /// <returns>本次选定的运行对象或匹配失败原因。</returns>
    internal async ValueTask<Result<PluginRuntime>> SelectAsync(
        PluginCapabilityInfo operation, string? specified, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_plugins)
        {
            if (_shutdown != null)
                throw new OperationCanceledException("宿主正在退出。");
        }
        if (specified != null)
            return MatchProvider(operation, specified);

        string? preferred = GetDefaultProvider(operation.ContractId, operation.Id);
        PluginRuntime? first = null;
        List<PluginDetails>? choices = null;
        foreach (var candidate in _plugins.Values)
        {
            if (!candidate.IsAvailable || !candidate.Details.Capabilities.Any(item => item.Matches(operation)))
                continue;
            if (candidate.Details.Id == preferred)
                return Result.Success(candidate);
            if (first == null)
                first = candidate;
            else
                (choices ??= new List<PluginDetails> { first.Details }).Add(candidate.Details);
        }
        if (first == null)
            return Result.Failure<PluginRuntime>("没有提供该操作的可用插件。", errorCode: ErrorCodes.CapabilityNotFound);
        if (choices == null)
            return Result.Success(first);
        var id = await _prompt.ChooseProviderAsync(operation.Id, choices, token);
        token.ThrowIfCancellationRequested();
        if (id == null || !choices.Any(choice => choice.Id == id))
            return Result.Failure<PluginRuntime>("无法完成插件选择。", errorCode: ErrorCodes.InternalError);
        lock (_plugins)
        {
            if (_shutdown != null)
                throw new OperationCanceledException("宿主正在退出。");
            return MatchProvider(operation, id);
        }
    }

    /// <summary>
    /// 核对已确定目标的契约及当前状态，失败时保留原目标。
    /// </summary>
    /// <param name="operation">调用方的操作声明。</param>
    /// <param name="pluginId">原提供者、本次指定或用户选定的插件。</param>
    /// <returns>目标运行对象或定向匹配失败原因。</returns>
    private Result<PluginRuntime> MatchProvider(PluginCapabilityInfo operation, string pluginId)
    {
        if (!_plugins.TryGetValue(pluginId, out var selected) ||
            !selected.Details.Capabilities.Any(item => item.Matches(operation)))
            return Result.Failure<PluginRuntime>("指定插件不存在或不支持该操作。", errorCode: ErrorCodes.CapabilityNotFound);
        return selected.IsAvailable ? Result.Success(selected) :
            Result.Failure<PluginRuntime>("指定插件当前不可用。", errorCode: ErrorCodes.PluginDisabled);
    }

    #endregion
}
