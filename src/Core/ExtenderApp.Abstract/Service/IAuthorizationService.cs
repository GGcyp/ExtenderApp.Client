using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Contracts;

namespace ExtenderApp.Abstract;

/// <summary>
/// 描述用户可查看的授权范围，不包含插件实例或可执行委托。
/// </summary>
public sealed record AuthorizationRequest
{
    /// <summary>
    /// 本条权限需要核对的主体。
    /// </summary>
    public required CallerIdentity Caller { get; init; }

    /// <summary>
    /// 当前待核对的主体标识。
    /// </summary>
    public string CallerId => Caller.Id;

    /// <summary>
    /// 来源类型。
    /// </summary>
    public CallerType CallerType => Caller.Type;

    /// <summary>
    /// 转发请求中另一个需要核验的主体，长期决定不保留调用链。
    /// </summary>
    public CallerIdentity? ForwardedFor { get; init; }

    /// <summary>
    /// 授权所属的调用会话。
    /// </summary>
    public required string SessionId { get; init; }

    /// <summary>
    /// 目标插件。
    /// </summary>
    public required string TargetPluginId { get; init; }

    /// <summary>
    /// 操作标识。
    /// </summary>
    public required string CapabilityId { get; init; }

    /// <summary>
    /// 待确认的权限。
    /// </summary>
    public required string Permission { get; init; }

    /// <summary>
    /// 资源类型。
    /// </summary>
    public required string ResourceType { get; init; }

    /// <summary>
    /// 实际资源或操作范围。
    /// </summary>
    public required string Resource { get; init; }

    /// <summary>
    /// 实际启动参数或接收方，供本次确认和复核，不落盘。
    /// </summary>
    public string? Details { get; init; }

    /// <summary>
    /// 业务操作与实际资源对应的风险。
    /// </summary>
    public required OperationRisk Risk { get; init; }

    /// <summary>
    /// 仅常规操作允许复用已确认的授权。
    /// </summary>
    public ConfirmationRequirement Confirmation => Risk is OperationRisk.Low or OperationRisk.Medium
        ? ConfirmationRequirement.None : ConfirmationRequirement.EveryCall;

    /// <summary>
    /// UI 是否可提供会话和长期允许选项。
    /// </summary>
    public bool CanAllowSession => Confirmation == ConfirmationRequirement.None;

    /// <summary>
    /// 决定有效期，尚未作出决定时只针对本次请求。
    /// </summary>
    public AuthorizationDuration Duration { get; init; } = AuthorizationDuration.Once;

    /// <summary>
    /// 授权裁决，等待用户确认时不得作为可复用许可。
    /// </summary>
    public AuthorizationDecision Decision { get; init; } = AuthorizationDecision.ConfirmationRequired;
}

/// <summary>
/// 由宿主界面收集提供者选择并展示核心确定的授权范围。
/// </summary>
public interface IAuthorizationPrompt
{
    /// <summary>
    /// 等待用户明确选择本次操作的提供者。
    /// </summary>
    /// <param name="capabilityId">待执行的操作标识。</param>
    /// <param name="candidates">符合条件的候选插件详情。</param>
    /// <param name="cancellationToken">本次选择的取消令牌。</param>
    /// <returns>选定的插件标识，无法显示选择窗口时返回空引用。</returns>
    /// <exception cref="OperationCanceledException">请求被取消，或用户取消选择、关闭窗口。</exception>
    Task<string?> ChooseProviderAsync(string capabilityId, IReadOnlyList<PluginDetails> candidates, CancellationToken cancellationToken);

    /// <summary>
    /// 等待用户明确选择授权期限或拒绝请求。
    /// </summary>
    /// <param name="request">本次请求。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>用户决定，关闭窗口视为拒绝。</returns>
    Task<(AuthorizationDecision Decision, AuthorizationDuration Duration)> ConfirmAsync(
        AuthorizationRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// 通知用户长期决定未能可靠保存。
    /// </summary>
    /// <param name="message">资料服务提供的失败原因。</param>
    /// <returns>提示完成任务。</returns>
    Task ReportSaveFailureAsync(string message);
}

/// <summary>
/// 提供会话许可和长期决定的查看和撤销入口。
/// </summary>
public interface IAuthorizationService
{
    /// <summary>
    /// 会话授权发生变化时通知管理界面。
    /// </summary>
    event Action? GrantsChanged;

    /// <summary>
    /// 获取当前可复用的授权。
    /// </summary>
    /// <returns>授权快照。</returns>
    IReadOnlyList<AuthorizationRequest> GetGrants();

    /// <summary>
    /// 撤销指定授权，使尚未执行的请求不能再沿用它。
    /// </summary>
    /// <param name="grant">要撤销的原授权。</param>
    /// <returns>撤销结果，长期授权保存失败时原决定仍然有效。</returns>
    ValueTask<Result> RevokeAsync(AuthorizationRequest grant);
}
