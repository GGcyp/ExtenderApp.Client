using ExtenderApp.Contracts;
using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 管理长期决定和会话许可，在启动和执行前复核身份及资源范围。
/// </summary>
internal sealed class AuthorizationService : IAuthorizationService
{
    /// <summary>
    /// 宿主提供的用户确认界面。
    /// </summary>
    private readonly IAuthorizationPrompt _prompt;

    /// <summary>
    /// 串行展示确认窗口，不阻塞已授权调用的业务执行。
    /// </summary>
    private readonly SemaphoreSlim _prompts = new(1, 1);

    /// <summary>
    /// 会话许可与长期决定，同时作为授权变更的同步对象。
    /// </summary>
    private readonly List<AuthorizationRequest> _grants = new();

    /// <summary>
    /// 宿主资料入口，长期决定提交成功后才更新内存。
    /// </summary>
    private readonly PluginDataStorage _storage;

    /// <summary>
    /// 长期决定读取失败时禁止绕过已有拒绝记录。
    /// </summary>
    private bool _loaded;

    /// <summary>
    /// 通知管理界面重新读取授权。
    /// </summary>
    public event Action? GrantsChanged;

    /// <summary>
    /// 初始化授权服务。
    /// </summary>
    /// <param name="prompt">用户确认入口。</param>
    /// <param name="storage">宿主资料入口。</param>
    public AuthorizationService(IAuthorizationPrompt prompt, PluginDataStorage storage)
    {
        _prompt = prompt;
        _storage = storage;
    }

    #region 长期授权

    /// <summary>
    /// 在插件发现前一次性读取并核对所有长期决定。
    /// </summary>
    /// <param name="token">宿主启动取消信号。</param>
    /// <returns>读取失败时供宿主展示的恢复提示。</returns>
    internal async ValueTask<string?> InitializeAsync(CancellationToken token)
    {
        var result = await _storage.LoadAsync<PermissionStoreData>(PermissionStoreData.Purpose, token);
        if (!result.IsSuccess && result.ErrorCode != StorageErrorCodes.StorageNotFound)
            return $"长期授权读取失败，已暂停能力调用。{result.Message}";
        lock (_grants)
        {
            if (result.IsSuccess)
            {
                if (result.Value?.Entries == null || !result.Value.Entries.TrueForAll(IsValid))
                    return "长期授权内容无效，请恢复 permissions.dat。";
                foreach (var entry in result.Value.Entries)
                    _grants.Add(new AuthorizationRequest
                    {
                        Caller = new CallerIdentity(entry.CallerType, entry.CallerId),
                        SessionId = string.Empty,
                        TargetPluginId = entry.TargetPluginId,
                        CapabilityId = entry.CapabilityId,
                        Permission = entry.PermissionId,
                        ResourceType = entry.ResourceType?.ToString() ?? "Operation",
                        Resource = entry.ResourceScope ?? entry.CapabilityId,
                        Risk = AuthorizationPolicy.RiskOf(entry.PermissionId),
                        Duration = AuthorizationDuration.Persistent,
                        Decision = entry.Decision == PersistentPermissionDecision.AllowAlways
                            ? AuthorizationDecision.Allowed : AuthorizationDecision.Denied
                    });
            }
            _loaded = true;
        }
        return null;
    }

    /// <summary>
    /// 核对落盘身份、决定和资源，拒绝无法可靠匹配的记录。
    /// </summary>
    /// <param name="entry">待核对的长期记录。</param>
    /// <returns>所有必填字段和资源有效时返回真。</returns>
    internal static bool IsValid(PermissionEntryData entry)
    {
        if (entry == null || !Enum.IsDefined(entry.CallerType) || string.IsNullOrWhiteSpace(entry.CallerId) ||
            !PluginInfo.IsValidId(entry.TargetPluginId) || string.IsNullOrWhiteSpace(entry.CapabilityId) ||
            string.IsNullOrWhiteSpace(entry.PermissionId) ||
            entry.Decision is not (PersistentPermissionDecision.AllowAlways or PersistentPermissionDecision.DenyAlways))
            return false;
        var scope = entry.ResourceScope;
        if (entry.ResourceType == null)
            return scope == null;
        if (string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsControl))
            return false;
        if (entry.ResourceType is ResourceType.File or ResourceType.Directory)
        {
            try
            {
                return scope.Length >= 3 && char.IsAsciiLetter(scope[0]) && scope[1] == ':' &&
                    Path.IsPathFullyQualified(scope) && !scope.AsSpan(2).Contains(':') &&
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(scope)) == scope;
            }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException)
            {
                return false;
            }
        }
        return entry.ResourceType switch
        {
            ResourceType.Plugin => PluginInfo.IsValidId(scope),
            ResourceType.Session or ResourceType.Task => Guid.TryParseExact(scope, "D", out var id) &&
                id != Guid.Empty && scope == id.ToString("D"),
            ResourceType.History => Enum.GetNames<ExtenderApp.History.Contracts.HistoryCategory>().Contains(scope),
            _ => false
        };
    }

    /// <summary>
    /// 在授权变更队列中提交候选记录，不写入临时许可或调用会话。
    /// </summary>
    /// <param name="add">新增的长期决定。</param>
    /// <param name="remove">待撤销的长期决定。</param>
    /// <param name="token">提交前的取消信号。</param>
    /// <returns>持久化结果。</returns>
    private async ValueTask<Result> SaveAsync(AuthorizationRequest? add, AuthorizationRequest? remove, CancellationToken token)
    {
        var data = new PermissionStoreData();
        lock (_grants)
        {
            foreach (var item in _grants)
                if (item.Duration == AuthorizationDuration.Persistent && !ReferenceEquals(item, remove))
                    data.Entries.Add(ToEntry(item));
        }
        if (add != null)
            data.Entries.Add(ToEntry(add));
        var result = await _storage.SaveAsync(PermissionStoreData.Purpose, data, token);
        if (result.IsSuccess)
        {
            lock (_grants)
            {
                if (remove != null)
                    _grants.RemoveAll(item => ReferenceEquals(item, remove));
                if (add != null)
                    _grants.Add(add);
            }
            GrantsChanged?.Invoke();
        }
        return result;
    }

    /// <summary>
    /// 将运行时决定转换为宿主长期授权记录。
    /// </summary>
    /// <param name="item">宿主确认的永久决定。</param>
    /// <returns>仅包含持久化字段的记录。</returns>
    private static PermissionEntryData ToEntry(AuthorizationRequest item) => new()
    {
        CallerType = item.CallerType,
        CallerId = item.CallerId,
        TargetPluginId = item.TargetPluginId,
        CapabilityId = item.CapabilityId,
        PermissionId = item.Permission,
        ResourceType = item.ResourceType == "Operation" ? null : Enum.Parse<ResourceType>(item.ResourceType),
        ResourceScope = item.ResourceType == "Operation" ? null : item.Resource,
        Decision = item.Decision == AuthorizationDecision.Allowed
            ? PersistentPermissionDecision.AllowAlways : PersistentPermissionDecision.DenyAlways
    };

    #endregion

    #region 会话管理

    /// <summary>
    /// 为可信入口创建独立调用会话，结束时移除其全部许可。
    /// </summary>
    /// <param name="callerType">宿主识别的原始主体类型。</param>
    /// <param name="callerId">宿主绑定的稳定身份。</param>
    /// <param name="ended">入口在会话结束时取消的令牌。</param>
    /// <returns>供调用上下文继承的会话标识和结束信号。</returns>
    internal (string Id, CancellationToken Ended, CallerType Type, string CallerId) BeginSession(
        CallerType callerType, string callerId, CancellationToken ended)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callerId);
        if (!ended.CanBeCanceled)
            throw new ArgumentException("调用会话必须提供结束信号。", nameof(ended));
        ended.ThrowIfCancellationRequested();
        string id = Guid.NewGuid().ToString("N");
        ended.Register(() =>
        {
            lock (_grants)
            {
                if (_grants.RemoveAll(item => item.SessionId == id) == 0)
                    return;
            }
            GrantsChanged?.Invoke();
        });
        return (id, ended, callerType, callerId);
    }

    /// <summary>
    /// 读取当前有效的会话授权。
    /// </summary>
    /// <returns>供权限管理界面显示的快照。</returns>
    public IReadOnlyList<AuthorizationRequest> GetGrants()
    {
        lock (_grants)
            return _grants.ToArray();
    }

    /// <summary>
    /// 按实例撤销许可，避免旧快照撤销后来重新授予的许可。
    /// </summary>
    /// <param name="grant">管理界面选定的原始许可。</param>
    /// <returns>撤销结果，长期决定需先写入资料。</returns>
    public async ValueTask<Result> RevokeAsync(AuthorizationRequest grant)
    {
        if (grant.Duration == AuthorizationDuration.Persistent)
        {
            await _prompts.WaitAsync();
            try
            {
                lock (_grants)
                    if (!_grants.Exists(item => ReferenceEquals(item, grant)))
                        return Result.Success();
                return await SaveAsync(null, grant, CancellationToken.None);
            }
            finally
            {
                _prompts.Release();
            }
        }
        lock (_grants)
        {
            if (_grants.RemoveAll(item => ReferenceEquals(item, grant)) == 0)
                return Result.Success();
        }
        GrantsChanged?.Invoke();
        return Result.Success();
    }

    #endregion

    #region 事件授权

    /// <summary>
    /// 检查订阅插件是否从同一发布者获得全部权限；投递时在授权锁内登记获准的在途回调。
    /// </summary>
    /// <param name="subscriber">订阅插件本次运行。</param>
    /// <param name="sessionId">订阅插件主动会话。</param>
    /// <param name="permissions">无需资源映射的操作权限。</param>
    /// <param name="mappings">事件要求的全部资源权限。</param>
    /// <param name="publisher">实际发布者，订阅时尚未指定。</param>
    /// <param name="resources">锁外读取的实际资源，订阅时为空。</param>
    /// <returns>订阅获准或投递已登记时返回真。</returns>
    internal bool AuthorizeEvent(PluginRuntime subscriber, string sessionId, string[] permissions,
        PluginResourceAttribute[] mappings, string? publisher = null, string[]? resources = null)
    {
        string pluginId = subscriber.Details.Id;
        lock (_grants)
        {
            if (publisher != null)
            {
                if (resources == null || !CoversEvent(pluginId, sessionId, publisher, permissions, mappings, resources))
                    return false;
                subscriber.EnterOperation();
                return true;
            }

            string first = mappings.Length == 0 ? permissions[0] : mappings[0].Permission;
            foreach (var grant in _grants)
            {
                if (grant.Decision == AuthorizationDecision.Allowed &&
                    (grant.Duration == AuthorizationDuration.Persistent ||
                        grant.Duration == AuthorizationDuration.Session && grant.SessionId == sessionId) &&
                    grant.Permission == first &&
                    CoversEvent(pluginId, sessionId, grant.TargetPluginId, permissions, mappings, null))
                    return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 在当前授权范围内逐项核对同一发布者的操作权限和资源映射。
    /// </summary>
    /// <param name="pluginId">订阅者标识。</param>
    /// <param name="sessionId">订阅者主动会话。</param>
    /// <param name="publisher">本次核对的发布者。</param>
    /// <param name="permissions">纯操作权限。</param>
    /// <param name="mappings">资源映射。</param>
    /// <param name="resources">实际资源，订阅时仅核对资源类型。</param>
    /// <returns>同一发布者的授权覆盖全部要求时返回真。</returns>
    private bool CoversEvent(string pluginId, string sessionId, string publisher, string[] permissions,
        PluginResourceAttribute[] mappings, string[]? resources)
    {
        for (int i = 0; i < mappings.Length + permissions.Length; i++)
        {
            var mapping = i < mappings.Length ? mappings[i] : null;
            string permission = mapping?.Permission ?? permissions[i - mappings.Length];
            string type = mapping?.ResourceType.ToString() ?? "Operation";
            bool found = false;
            foreach (var grant in _grants)
            {
                if (grant.CallerType != CallerType.Plugin || grant.CallerId != pluginId ||
                    grant.Duration != AuthorizationDuration.Persistent &&
                        (grant.Duration != AuthorizationDuration.Session || grant.SessionId != sessionId) ||
                    grant.TargetPluginId != publisher || grant.Permission != permission)
                    continue;
                bool matches;
                if (mapping == null)
                    matches = grant.ResourceType == "Operation" && grant.Resource == grant.CapabilityId;
                else if (resources == null)
                    matches = grant.ResourceType == type || type == nameof(ResourceType.File) &&
                        grant.ResourceType == nameof(ResourceType.Directory);
                else
                    matches = grant.ResourceType == type && grant.Resource == resources[i] ||
                        AuthorizationPolicy.CoversDirectory(grant, type, resources[i]);
                if (!matches)
                    continue;
                if (grant.Decision == AuthorizationDecision.Denied)
                {
                    if (resources != null || mapping == null)
                        return false;
                    continue;
                }
                if (grant.Decision == AuthorizationDecision.Allowed && grant.Confirmation == ConfirmationRequirement.None)
                    found = true;
            }
            if (!found)
                return false;
        }
        return true;
    }

    #endregion

    #region 调用授权

    /// <summary>
    /// 确认全部权限，在启动前及取得目标实现后复核，授权仍有效时执行操作。
    /// </summary>
    /// <typeparam name="TContract">本次调用的公开业务接口。</typeparam>
    /// <param name="call">核心确定的本次身份及目标。</param>
    /// <param name="operation">生成的操作声明。</param>
    /// <param name="read">读取当前实参中的授权资源。</param>
    /// <param name="target">本次选定的提供者。</param>
    /// <param name="prepare">启动或复用已选定的插件。</param>
    /// <param name="execute">直接进入目标方法的委托。</param>
    /// <param name="cancellationToken">已关联请求、发起插件和原始会话的取消令牌。</param>
    /// <param name="details">从本次实参读取启动参数或接收方的宿主委托。</param>
    /// <returns>通过全部授权并执行时返回真，拒绝时返回假。</returns>
    internal async ValueTask<bool> InvokeAsync<TContract>(CallContext call, PluginCapabilityInfo operation,
        Func<PluginResourceInfo, object?> read, PluginRuntime target,
        Func<CancellationToken, Task> prepare, Func<TContract, CancellationToken, ValueTask> execute,
        CancellationToken cancellationToken, Func<string?>? details = null) where TContract : class
    {
        if (!Enum.IsDefined(call.CallerType) || string.IsNullOrWhiteSpace(call.CallerId) ||
            !Enum.IsDefined(call.DirectCaller.Type) || string.IsNullOrWhiteSpace(call.DirectCaller.Id) ||
            target.Details.Id != call.TargetPluginId || string.IsNullOrWhiteSpace(call.CapabilityId) ||
            string.IsNullOrWhiteSpace(call.SessionId) || !call.SessionEnded.CanBeCanceled)
            return false;

        var token = cancellationToken;
        token.ThrowIfCancellationRequested();
        var requests = AuthorizationPolicy.Resolve(call, operation, read, details?.Invoke());
        if (requests == null || requests.Count == 0 ||
            requests.Exists(static item => item.Risk is not (OperationRisk.Low or OperationRisk.Medium or OperationRisk.High)))
            return false;

        lock (_grants)
            if (!_loaded || requests.Exists(IsDenied))
                return false;

        var used = new List<AuthorizationRequest>();
        foreach (var request in requests)
        {
            if (await ConfirmAsync(request, used, call.SessionEnded, token) != AuthorizationDecision.Allowed)
                return false;
        }

        if (!Recheck(call, operation, read, details, requests, used, token))
            return false;
        await prepare(token);
        token.ThrowIfCancellationRequested();
        var stopping = target.EnterOperation();
        try
        {
            using var execution = CancellationTokenSource.CreateLinkedTokenSource(token, stopping);
            var service = target.Resolve<TContract>();
            if (!Recheck(call, operation, read, details, requests, used, execution.Token))
                return false;
            await call.RunAsync(service, execute, execution.Token);
            return true;
        }
        finally
        {
            target.LeaveOperation();
        }
    }

    /// <summary>
    /// 排队后重新查找可复用许可，高风险请求只接受单次明确放行。
    /// </summary>
    /// <param name="request">当前权限对应的实际目标。</param>
    /// <param name="used">本次调用依赖的会话许可。</param>
    /// <param name="sessionEnded">原始会话的结束信号。</param>
    /// <param name="token">请求和会话共同的取消令牌。</param>
    /// <returns>仅明确允许时继续执行。</returns>
    private async ValueTask<AuthorizationDecision> ConfirmAsync(AuthorizationRequest request, List<AuthorizationRequest> used,
        CancellationToken sessionEnded, CancellationToken token)
    {
        await _prompts.WaitAsync(token);
        try
        {
            lock (_grants)
            {
                if (IsDenied(request))
                    return AuthorizationDecision.Denied;
                if (request.Confirmation == ConfirmationRequirement.None)
                {
                    var existing = _grants.Find(item => item.Decision == AuthorizationDecision.Allowed &&
                        AuthorizationPolicy.Covers(item, request));
                    if (existing != null)
                    {
                        used.Add(existing);
                        return AuthorizationDecision.Allowed;
                    }
                }
            }

            var (decision, duration) = await _prompt.ConfirmAsync(request, token);
            if (decision is not (AuthorizationDecision.Allowed or AuthorizationDecision.Denied))
                return AuthorizationDecision.Denied;
            if (duration == AuthorizationDuration.Once)
                return decision;
            if (decision == AuthorizationDecision.Allowed && request.Confirmation == ConfirmationRequirement.EveryCall)
                return AuthorizationDecision.Denied;
            if (duration == AuthorizationDuration.Persistent)
            {
                var persistent = request with
                {
                    SessionId = string.Empty,
                    Decision = decision,
                    Duration = duration,
                    ForwardedFor = null,
                    Details = null
                };
                var result = await SaveAsync(persistent, null, token);
                if (!result.IsSuccess)
                {
                    await _prompt.ReportSaveFailureAsync(result.Message ?? "无法保存长期决定。");
                    return AuthorizationDecision.Denied;
                }
                if (decision == AuthorizationDecision.Allowed)
                    used.Add(persistent);
                return decision;
            }
            if (duration != AuthorizationDuration.Session || decision != AuthorizationDecision.Allowed)
                return AuthorizationDecision.Denied;

            lock (_grants)
            {
                sessionEnded.ThrowIfCancellationRequested();
                token.ThrowIfCancellationRequested();
                var grant = request with { Decision = decision, Duration = duration };
                _grants.Add(grant);
                used.Add(grant);
            }
            GrantsChanged?.Invoke();
            return AuthorizationDecision.Allowed;
        }
        finally
        {
            _prompts.Release();
        }
    }

    /// <summary>
    /// 比较最新参数及原授权实例，防止目标替换或撤销后重新授权使旧请求继续。
    /// </summary>
    /// <param name="call">当前调用。</param>
    /// <param name="operation">生成的操作声明。</param>
    /// <param name="read">读取当前实参中的授权资源。</param>
    /// <param name="details">高风险操作详情读取入口。</param>
    /// <param name="requests">已确认的请求。</param>
    /// <param name="used">原会话授权。</param>
    /// <param name="token">调用取消令牌。</param>
    /// <returns>是否仍可继续执行。</returns>
    private bool Recheck(CallContext call, PluginCapabilityInfo operation,
        Func<PluginResourceInfo, object?> read, Func<string?>? details,
        List<AuthorizationRequest> requests, List<AuthorizationRequest> used, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = AuthorizationPolicy.Resolve(call, operation, read, details?.Invoke());
        if (current == null || !current.SequenceEqual(requests))
            return false;
        lock (_grants)
        {
            call.SessionEnded.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            return !requests.Exists(IsDenied) && used.TrueForAll(grant => _grants.Exists(item => ReferenceEquals(item, grant)));
        }
    }

    /// <summary>
    /// 持有授权锁时检查全部匹配范围，拒绝优先于更具体的允许记录。
    /// </summary>
    /// <param name="request">待执行的权限及资源。</param>
    /// <returns>存在适用的长期拒绝时返回真。</returns>
    private bool IsDenied(AuthorizationRequest request) =>
        request.Risk == OperationRisk.Prohibited ||
        _grants.Exists(item => item.Decision == AuthorizationDecision.Denied && AuthorizationPolicy.Covers(item, request));

    #endregion
}
