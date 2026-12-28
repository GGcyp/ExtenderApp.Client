using System.Diagnostics;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using Microsoft.Extensions.Logging;

namespace ExtenderApp.Services;

/// <summary>
/// 为宿主用户、插件或助手对话创建绑定原始身份的强类型代理。
/// </summary>
/// <param name="host">登记公开契约的宿主。</param>
/// <param name="source">主动调用的插件，用户入口为空。</param>
/// <param name="session">入口所属会话。</param>
internal sealed class CapabilityService(PluginService host, string? source,
    (string Id, CancellationToken Ended, CallerType Type, string CallerId) session)
    : ICapabilityService, IHistoryQueryService
{
    /// <summary>
    /// 只交给生成的代理使用的调度入口。
    /// </summary>
    private readonly Dispatcher _dispatcher = new(host, source, session);

    /// <summary>
    /// 使用当前入口的实际身份汇总历史，不切换到宿主用户会话。
    /// </summary>
    /// <param name="query">本次明确选择的查询范围。</param>
    /// <param name="cancellationToken">当前等待的取消信号。</param>
    /// <returns>按来源授权的历史和来源状态。</returns>
    ValueTask<Result<HistoryQueryResult>> IHistoryQueryService.QueryAsync(HistoryQuery query, CancellationToken cancellationToken)
        => new HistoryQueryService(this).QueryAsync(query, cancellationToken);

    /// <summary>
    /// 获取自动匹配的契约代理。
    /// </summary>
    /// <typeparam name="T">业务契约。</typeparam>
    /// <returns>强类型代理。</returns>
    public T Get<T>() where T : class => host.CreateProxy<T>(_dispatcher, null);

    /// <summary>
    /// 获取定向调用的契约代理。
    /// </summary>
    /// <typeparam name="T">业务契约。</typeparam>
    /// <param name="pluginId">提供者标识。</param>
    /// <returns>强类型代理。</returns>
    public T Get<T>(string pluginId) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        return host.CreateProxy<T>(_dispatcher, pluginId);
    }

    /// <summary>
    /// 为分类查询和隐私管理选择该类别的实际提供者。
    /// </summary>
    /// <param name="category">历史类别。</param>
    /// <param name="cancellationToken">请求取消信号。</param>
    /// <returns>该类别的提供者标识或选择失败原因。</returns>
    internal async ValueTask<Result<string>> SelectHistoryAsync(HistoryCategory category, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CallContext.TryCapture(source, out var parent))
            return Result.Failure<string>("调用已结束或发起插件不匹配。", errorCode: ErrorCodes.PermissionDenied);
        using var lifetime = LinkRequest(parent, session.Ended, cancellationToken);
        var selection = await host.SelectAsync(host.HistoryOperation(category), null, lifetime.Token);
        return selection.IsSuccess
            ? Result.Success<string>(selection.Value!.Details.Id)
            : Result.Failure<string>(selection.Message, selection.ResultException, selection.ErrorCode);
    }

    /// <summary>
    /// 使提供者选择和定向调用随请求、发起方或原始会话结束而取消。
    /// </summary>
    /// <param name="parent">入口已核对的上层调用。</param>
    /// <param name="ended">发起方会话的结束信号。</param>
    /// <param name="request">本次请求的取消信号。</param>
    /// <returns>本次调用使用的关联令牌源。</returns>
    private static CancellationTokenSource LinkRequest(CallContext? parent, CancellationToken ended, CancellationToken request)
    {
        if (parent == null)
            return CancellationTokenSource.CreateLinkedTokenSource(ended, request);
        if (!request.CanBeCanceled || request == parent.ExecutionToken)
            return CancellationTokenSource.CreateLinkedTokenSource(ended, parent.SessionEnded, parent.ExecutionToken);
        return CancellationTokenSource.CreateLinkedTokenSource(ended, parent.SessionEnded, parent.ExecutionToken, request);
    }

    /// <summary>
    /// 逐次核对调用身份、提供者和授权，管理目标运行中的在途操作。
    /// </summary>
    /// <param name="host">插件宿主。</param>
    /// <param name="source">主动调用方。</param>
    /// <param name="session">主动调用会话。</param>
    private sealed class Dispatcher(PluginService host, string? source,
        (string Id, CancellationToken Ended, CallerType Type, string CallerId) session)
        : ICapabilityDispatcher
    {
        /// <summary>
        /// 定向执行一个生成的公开操作。
        /// </summary>
        /// <typeparam name="TContract">公开接口。</typeparam>
        /// <typeparam name="TResult">结果类型。</typeparam>
        /// <param name="pluginId">指定提供者。</param>
        /// <param name="operation">操作声明。</param>
        /// <param name="resource">实际资源读取入口。</param>
        /// <param name="invoke">业务调用入口。</param>
        /// <param name="failure">失败结果创建入口。</param>
        /// <param name="cancellationToken">调用取消信号。</param>
        /// <returns>本次操作结果。</returns>
        public async ValueTask<TResult> InvokeAsync<TContract, TResult>(string? pluginId, PluginCapabilityInfo operation,
            Func<PluginResourceInfo, object?> resource, Func<TContract, CancellationToken, ValueTask<TResult>> invoke,
            Func<string, Exception?, string, TResult> failure, CancellationToken cancellationToken)
            where TContract : class where TResult : struct
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CallContext.TryCapture(source, out var parent))
                return failure("调用已结束或发起插件不匹配。", null, ErrorCodes.PermissionDenied);
            using var activity = new Activity(operation.Id).Start();
            using var lifetime = LinkRequest(parent, session.Ended, cancellationToken);
            var token = lifetime.Token;
            try
            {
                token.ThrowIfCancellationRequested();
                string? owner = null;
                Guid submittedTask = Guid.Empty;
                foreach (var mapping in operation.Resources)
                {
                    if (mapping.ResourceType is not (ResourceType.Task or ResourceType.Session))
                        continue;
                    var (provider, identity) = AuthorizationPolicy.ReadIdentity(mapping.ResourceType, resource(mapping));
                    if (provider == null)
                        return failure("任务或会话标识无效。", null, ErrorCodes.InvalidArgument);
                    if (owner != null && provider != owner)
                        return failure("任务或会话属于不同插件，无法合并调用。", null, ErrorCodes.PermissionDenied);
                    if (mapping.ResourceType == ResourceType.Task && operation.ExecutionMode == PluginExecutionMode.BackgroundTask)
                    {
                        if (submittedTask != Guid.Empty && submittedTask != identity)
                            return failure("后台操作的预分配任务标识不一致。", null, ErrorCodes.InvalidArgument);
                        submittedTask = identity;
                    }
                    owner = provider;
                }

                if (owner != null && pluginId != null && owner != pluginId)
                    return failure("指定插件与任务或会话归属不一致。", null, ErrorCodes.PermissionDenied);
                var selection = await host.SelectAsync(operation, owner ?? pluginId, token);
                if (!selection.IsSuccess)
                    return failure(selection.Message!, selection.ResultException, selection.ErrorCode!);
                var target = selection.Value!;
                var targetId = target.Details.Id!;
                if (targetId == source && !target.IsRunning)
                    return failure("插件初始化期间不能等待自身启动。", null, ErrorCodes.PluginDisabled);
                var call = new CallContext(parent, session, source, targetId, operation.Id);
                TResult result = default;
                bool allowed = await host.Authorization.InvokeAsync<TContract>(call, operation, resource, target,
                    ct => host.LoadPluginAsync(targetId, ct),
                    async (service, ct) => { result = await invoke(service, ct); }, token);
                if (!allowed)
                {
                    host.Logger.LogWarning("调用 {TraceId} 从 {OriginalType} 经 {DirectType} 访问 {PluginId} 的 {Operation}，裁决 {Outcome}，错误码 {ErrorCode}。",
                        activity.TraceId, call.OriginalCaller.Type, call.DirectCaller.Type, targetId, operation.Id,
                        "denied", ErrorCodes.PermissionDenied);
                    return failure("未获准执行本次操作。", null, ErrorCodes.PermissionDenied);
                }
                if (operation.ExecutionMode == PluginExecutionMode.BackgroundTask &&
                    (result is not Result<PluginTaskId> accepted ||
                     accepted.IsSuccess && (accepted.Value.PluginId != targetId || accepted.Value.TaskId == Guid.Empty ||
                        submittedTask != Guid.Empty && accepted.Value.TaskId != submittedTask)))
                {
                    host.Logger.LogError("插件 {PluginId} 的后台操作 {Operation} 返回了无效的任务标识，执行结果 {Outcome}，错误码 {ErrorCode}。",
                        targetId, operation.Id, "failed", ErrorCodes.InternalError);
                    return failure("后台任务标识无效。", null, ErrorCodes.InternalError);
                }
                host.Logger.LogInformation("调用 {TraceId} 从 {OriginalType} 经 {DirectType} 获准访问 {PluginId} 的 {Operation}，调度结果 {Outcome}，耗时 {ElapsedMs} 毫秒。",
                    activity.TraceId, call.OriginalCaller.Type, call.DirectCaller.Type, targetId, operation.Id,
                    "returned", (DateTime.UtcNow - activity.StartTimeUtc).TotalMilliseconds);
                return result;
            }
            catch (TimeoutException) when (!token.IsCancellationRequested)
            {
                host.Logger.LogWarning("插件操作 {Operation} 超时，执行结果 {Outcome}，错误码 {ErrorCode}。",
                    operation.Id, "timeout", ErrorCodes.Timeout);
                return failure("插件操作超时。", null, ErrorCodes.Timeout);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                host.Logger.LogError(error, "插件操作 {Operation} 失败，执行结果 {Outcome}，错误码 {ErrorCode}。",
                    operation.Id, "failed", ErrorCodes.InternalError);
                return failure("插件操作失败。", null, ErrorCodes.InternalError);
            }
        }
    }
}
