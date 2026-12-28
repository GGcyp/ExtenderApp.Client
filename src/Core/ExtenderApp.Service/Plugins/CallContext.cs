using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 由宿主为单次调用创建上下文，跨插件转交时继承原始身份。
/// </summary>
internal sealed class CallContext : ICallContext
{
    /// <summary>
    /// 随当前异步执行链传播的调用上下文。
    /// </summary>
    private static readonly AsyncLocal<CallContext?> Slot = new();

    /// <summary>
    /// 标识已退出的调用，防止派生后台任务继续使用旧上下文。
    /// </summary>
    private volatile bool _finished;

    /// <summary>
    /// 获取尚在执行的调用。
    /// </summary>
    internal static CallContext? Current => Slot.Value is { _finished: false } call ? call : null;

    /// <summary>
    /// 在代理入口核对实际发起插件并固定转交身份，拒绝已结束的异步调用链。
    /// </summary>
    /// <param name="source">入口绑定的插件标识，宿主用户入口为空。</param>
    /// <param name="parent">本次转交的上层调用，独立发起时为空。</param>
    /// <returns>入口身份与当前执行范围一致时返回真。</returns>
    internal static bool TryCapture(string? source, out CallContext? parent)
    {
        parent = Slot.Value;
        return parent == null || !parent._finished && parent.TargetPluginId == source;
    }

    /// <summary>
    /// 原始调用方标识。
    /// </summary>
    public string CallerId => OriginalCaller.Id;

    /// <summary>
    /// 原始调用来源。
    /// </summary>
    public CallerType CallerType => OriginalCaller.Type;

    /// <summary>
    /// 经宿主绑定的原始主体，跨插件转发时保持不变。
    /// </summary>
    public CallerIdentity OriginalCaller { get; }

    /// <summary>
    /// 原始调用会话。
    /// </summary>
    public string SessionId { get; }

    /// <summary>
    /// 原始调用会话结束信号。
    /// </summary>
    internal CancellationToken SessionEnded { get; }

    /// <summary>
    /// 当前业务执行的取消信号，供后续转交继承请求及运行期取消。
    /// </summary>
    internal CancellationToken ExecutionToken { get; private set; }

    /// <summary>
    /// 本次直接提交调用的主体，插件转发时取该插件身份。
    /// </summary>
    public CallerIdentity DirectCaller { get; }

    /// <summary>
    /// 本次目标插件。
    /// </summary>
    public string TargetPluginId { get; }

    /// <summary>
    /// 本次操作标识。
    /// </summary>
    public string CapabilityId { get; }

    /// <summary>
    /// 使用宿主识别的身份及已经选定的目标建立调用。
    /// </summary>
    /// <param name="parent">代理入口已核对的上层调用。</param>
    /// <param name="session">宿主创建的会话及结束信号。</param>
    /// <param name="sourcePluginId">发起插件。</param>
    /// <param name="targetPluginId">目标插件。</param>
    /// <param name="capabilityId">实际操作。</param>
    internal CallContext(CallContext? parent, (string Id, CancellationToken Ended, CallerType Type, string CallerId) session,
        string? sourcePluginId, string targetPluginId, string capabilityId)
    {
        OriginalCaller = parent?.OriginalCaller ?? new CallerIdentity(session.Type, session.CallerId);
        SessionId = parent?.SessionId ?? session.Id;
        SessionEnded = parent?.SessionEnded ?? session.Ended;
        DirectCaller = sourcePluginId == null ? OriginalCaller : new CallerIdentity(CallerType.Plugin, sourcePluginId);
        TargetPluginId = targetPluginId;
        CapabilityId = capabilityId;
    }

    /// <summary>
    /// 在本次调用范围内执行目标方法，并在退出时恢复上层调用。
    /// </summary>
    /// <typeparam name="TContract">本次调用的公开接口。</typeparam>
    /// <param name="service">复核授权后使用的目标实现。</param>
    /// <param name="execute">目标方法。</param>
    /// <param name="token">本次调用取消令牌。</param>
    /// <returns>目标执行任务。</returns>
    internal async ValueTask RunAsync<TContract>(TContract service,
        Func<TContract, CancellationToken, ValueTask> execute, CancellationToken token) where TContract : class
    {
        var previous = Slot.Value;
        ExecutionToken = token;
        Slot.Value = this;
        try
        {
            await execute(service, token);
        }
        finally
        {
            _finished = true;
            Slot.Value = previous;
        }
    }

    /// <summary>
    /// 在独立的身份边界内执行插件生命周期操作或事件回调。
    /// </summary>
    /// <param name="execute">独立执行的操作。</param>
    /// <returns>操作完成任务。</returns>
    internal static async ValueTask RunDetachedAsync(Func<ValueTask> execute)
    {
        var previous = Slot.Value;
        Slot.Value = null;
        try
        {
            await execute();
        }
        finally
        {
            Slot.Value = previous;
        }
    }
}
