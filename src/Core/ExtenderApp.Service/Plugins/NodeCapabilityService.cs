using ExtenderApp.Communication;
using Microsoft.Extensions.Logging;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Torrents.Contracts;
using ExtenderApp.Torrents.Contracts.Generated;

namespace ExtenderApp.Services;

/// <summary>
/// 将一次已认证的节点连接限定到选定的提供者和调用会话。连接关闭后须重新绑定。
/// </summary>
internal sealed class NodeCapabilityService : ICapabilityService, IAsyncDisposable
{
    /// <summary>
    /// 使用本端登记的代理校验实际业务参数。
    /// </summary>
    private readonly PluginService _host;

    /// <summary>
    /// 对端在当前连接中已绑定的唯一提供者。
    /// </summary>
    private readonly string _provider;

    /// <summary>
    /// 宿主对当前身份、节点和具体任务的逐次审批。
    /// </summary>
    private readonly Func<Guid, string, PluginTaskId, CancellationToken, ValueTask<bool>> _authorize;

    /// <summary>
    /// 仅在批准调用后使用的传输代理。
    /// </summary>
    private readonly ITorrentService _remote;

    /// <summary>
    /// 本次认证对应的消息连接。
    /// </summary>
    private readonly MessageConnection _connection;

    /// <summary>
    /// 通过对端认证确认的稳定节点标识。
    /// </summary>
    internal Guid NodeId { get; }

    /// <summary>
    /// 消息循环结束后，原连接不可再用于能力请求。
    /// </summary>
    internal Task Completion => _connection.Completion;

    /// <summary>
    /// 协议握手成功后方可对外提供能力。
    /// </summary>
    internal Task Ready => _connection.Ready;

    /// <summary>
    /// 在身份和提供者核验完成后接管专属连接。首批仅允许出站查询和取消。
    /// </summary>
    /// <param name="host">已登记业务契约的桌面宿主。</param>
    /// <param name="nodeId">已核验的目标节点。</param>
    /// <param name="provider">已选定并绑定的远端提供者。</param>
    /// <param name="transport">已认证的双向传输流。</param>
    /// <param name="exportCaller">从受信任的宿主会话取得每次请求的来源引用。</param>
    /// <param name="authorize">按操作及完整任务标识复核权限。</param>
    internal NodeCapabilityService(PluginService host, Guid nodeId, string provider, AuthenticatedTransport transport,
        Func<string, string?> exportCaller,
        Func<Guid, string, PluginTaskId, CancellationToken, ValueTask<bool>> authorize)
    {
        if (nodeId == Guid.Empty || !PluginInfo.IsValidId(provider))
            throw new ArgumentException("节点或提供者标识无效。");
        NodeId = nodeId;
        _provider = provider;
        _host = host;
        _authorize = authorize;
        var builder = MessageConnection.CreateSerializerBuilder();
        PluginBindings.RegisterFormatters(builder);
        _connection = new MessageConnection(transport.Stream, new MessageRouter(), builder, new ConnectionOptions
        {
            Source = transport.Source,
            IsCriticalOperation = static operation => operation == "torrents.cancel",
            Audit = audit => host.Logger.LogInformation(
                "节点 {NodeId} 提供者 {Provider} 操作 {Operation} 请求 {RequestId} 追踪 {TraceId}",
                nodeId, audit.Provider, audit.Operation, audit.RequestId, audit.TraceId),
            ExportCaller = operation => exportCaller(operation) is { Length: > 0 } caller
                ? caller : throw new UnauthorizedAccessException("未取得有效的调用来源。"),
            EnterCallerScope = static (_, _) => null
        });
        _remote = PluginBindings.CreateRemote<ITorrentService>(new Transport(_connection, provider));
    }

    #region 任务调度

    /// <summary>
    /// 获取本节点已选提供者的授权代理。
    /// </summary>
    /// <typeparam name="T">公开业务契约。</typeparam>
    /// <returns>绑定原提供者的本端校验代理。</returns>
    public T Get<T>() where T : class => Get<T>(_provider);

    /// <summary>
    /// 核对目标提供者，禁止在当前连接上改投其他插件。
    /// </summary>
    /// <typeparam name="T">公开业务契约。</typeparam>
    /// <param name="pluginId">任务所属插件。</param>
    /// <returns>绑定目标的本端校验代理。</returns>
    public T Get<T>(string pluginId) where T : class
    {
        if (pluginId != _provider || typeof(T) != typeof(ITorrentService))
            throw new InvalidOperationException("该连接未绑定所请求的提供者或契约。");
        return _host.CreateProxy<T>(new Dispatcher(this), pluginId);
    }

    /// <summary>
    /// 调用委托只由生成代理构造，插件无法通过公开服务取得传输代理。
    /// </summary>
    /// <param name="scope">已经认证的节点作用域。</param>
    private sealed class Dispatcher(NodeCapabilityService scope) : ICapabilityDispatcher
    {
        /// <summary>
        /// 只转发已核准的原任务请求，断线或超时均不重发。
        /// </summary>
        /// <typeparam name="TContract">生成代理所属契约。</typeparam>
        /// <typeparam name="TResult">契约返回的业务结果。</typeparam>
        /// <param name="pluginId">选定的提供者。</param>
        /// <param name="operation">生成器登记的操作。</param>
        /// <param name="resource">从本次参数提取资源。</param>
        /// <param name="invoke">调用生成的远端代理。</param>
        /// <param name="failure">生成契约规定的失败结果。</param>
        /// <param name="cancellationToken">本次等待的取消令牌。</param>
        /// <returns>原节点的业务结果或本端拒绝原因。</returns>
        async ValueTask<TResult> ICapabilityDispatcher.InvokeAsync<TContract, TResult>(
            string? pluginId, PluginCapabilityInfo operation, Func<PluginResourceInfo, object?> resource,
            Func<TContract, CancellationToken, ValueTask<TResult>> invoke, Func<string, Exception?, string, TResult> failure,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pluginId != scope._provider || scope._remote is not TContract remote ||
                operation.Id is not ("torrents.status" or "torrents.cancel") ||
                operation.Resources is not [{ ResourceType: ResourceType.Task } mapping] ||
                resource(mapping) is not PluginTaskId task || task.PluginId != scope._provider || task.TaskId == Guid.Empty ||
                !await scope._authorize(scope.NodeId, operation.Id, task, cancellationToken).ConfigureAwait(false))
                return failure("未获准操作目标节点上的该任务。", null, ErrorCodes.PermissionDenied);

            var result = await invoke(remote, cancellationToken).ConfigureAwait(false);
            if (result is Result<TorrentTaskInfo> status && status.IsSuccess && status.Value?.TaskId != task)
                return failure("节点返回的任务与查询目标不符。", null, ErrorCodes.InternalError);
            return result;
        }
    }

    #endregion

    /// <summary>
    /// 关闭本地连接，不向节点提交任务取消请求。
    /// </summary>
    /// <returns>消息循环结束任务。</returns>
    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    /// <summary>
    /// 仅供生成代理访问已绑定连接，避免向业务调用方暴露任意消息发送入口。
    /// </summary>
    /// <param name="connection">本作用域独占的连接。</param>
    /// <param name="provider">认证后选定的网关插件路由。</param>
    private sealed class Transport(MessageConnection connection, string provider) : IRemoteCapabilityTransport
    {
        /// <summary>
        /// 使用通信库的请求编号和单帧编码发送一次请求。
        /// </summary>
        /// <typeparam name="TRequest">生成的请求参数。</typeparam>
        /// <typeparam name="TResponse">声明的响应数据。</typeparam>
        /// <param name="operation">契约操作标识。</param>
        /// <param name="request">本次参数。</param>
        /// <param name="cancellationToken">本地等待令牌。</param>
        /// <returns>本连接返回的结果。</returns>
        public ValueTask<Result<TResponse>> RequestAsync<TRequest, TResponse>(string operation,
            TRequest request, CancellationToken cancellationToken) =>
            connection.RequestForAsync<TRequest, TResponse>(provider, operation, request, cancellationToken);
    }
}
