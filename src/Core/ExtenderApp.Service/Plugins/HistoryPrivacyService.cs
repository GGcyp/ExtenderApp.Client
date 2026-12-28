using ExtenderApp.History.Contracts;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 在宿主内共享当前无痕状态，插件只能通过只读接口读取。
/// </summary>
internal sealed class PrivacyContext : IPrivacyContext
{
    /// <summary>
    /// 由宿主界面修改，供各插件在活动发生时跨线程读取。
    /// </summary>
    private volatile bool _isPrivateMode;

    /// <summary>
    /// 获取本次运行的无痕状态，仅允许宿主内部修改。
    /// </summary>
    public bool IsPrivateMode
    {
        get => _isPrivateMode;
        internal set => _isPrivateMode = value;
    }
}

/// <summary>
/// 协调宿主设置页的隐私操作，保存策略及历史始终由目标插件维护。
/// </summary>
internal sealed class HistoryPrivacyService : IHistoryPrivacyService
{
    /// <summary>
    /// 与所有已接入插件共享的本次运行状态。
    /// </summary>
    private readonly PrivacyContext _privacy;

    /// <summary>
    /// 供用户管理历史的宿主能力入口。
    /// </summary>
    private readonly CapabilityService _capabilities;

    /// <summary>
    /// 将设置窗口绑定至宿主共享的无痕状态。
    /// </summary>
    /// <param name="privacy">本次宿主运行的隐私上下文。</param>
    /// <param name="plugins">为用户提供调用会话的插件服务。</param>
    public HistoryPrivacyService(PrivacyContext privacy, PluginService plugins)
    {
        _privacy = privacy;
        _capabilities = plugins.UserCapabilities;
    }

    /// <summary>
    /// 由宿主设置窗口切换临时无痕模式，不修改任何插件的保存策略。
    /// </summary>
    public bool IsPrivateMode
    {
        get => _privacy.IsPrivateMode;
        set
        {
            if (!CallContext.TryCapture(null, out _))
                throw new UnauthorizedAccessException("仅用户可切换临时无痕模式。");
            _privacy.IsPrivateMode = value;
        }
    }

    #region 历史管理

    /// <summary>
    /// 读取插件正在使用的保存策略。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>当前策略或读取失败原因。</returns>
    public async ValueTask<Result<HistoryRetentionPolicy>> GetPolicyAsync(HistoryCategory category,
        CancellationToken cancellationToken = default)
    {
        var provider = await SelectProviderAsync(category, cancellationToken);
        if (!provider.IsSuccess)
            return Result.Failure<HistoryRetentionPolicy>(provider.Message, provider.ResultException, provider.ErrorCode);
        return await provider.Value!.GetPolicyAsync(category, cancellationToken);
    }

    /// <summary>
    /// 应用保存策略，关闭记录时保留已有历史，缩短期限时清理过期记录。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="policy">用户选择的保存策略。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>策略是否成功应用。</returns>
    public async ValueTask<Result> SetPolicyAsync(HistoryCategory category,
        HistoryRetentionPolicy policy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var provider = await SelectProviderAsync(category, cancellationToken);
        if (!provider.IsSuccess)
            return provider;
        return await provider.Value!.SetPolicyAsync(category, policy, cancellationToken);
    }

    /// <summary>
    /// 清除该类别的全部历史和关联续播位置，保留用户文件、播放列表和运行任务。
    /// </summary>
    /// <param name="category">目标历史类别。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>清除结果，旧会话和排队写入不得恢复清除的记录。</returns>
    public async ValueTask<Result> ClearHistoryAsync(HistoryCategory category,
        CancellationToken cancellationToken = default)
    {
        var provider = await SelectProviderAsync(category, cancellationToken);
        if (!provider.IsSuccess)
            return provider;
        return await provider.Value!.ClearHistoryAsync(category, cancellationToken);
    }

    /// <summary>
    /// 限制用户管理入口，将策略操作定向到实际负责该类别查询的插件。
    /// </summary>
    /// <param name="category">请求管理的历史类别。</param>
    /// <param name="cancellationToken">本次请求的取消令牌。</param>
    /// <returns>该类别提供者的管理代理或无法执行操作的原因。</returns>
    private async ValueTask<Result<IHistoryPolicyProvider>> SelectProviderAsync(HistoryCategory category,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CallContext.TryCapture(null, out _))
            return Result.Failure<IHistoryPolicyProvider>("仅用户可管理历史记录。", errorCode: ErrorCodes.PermissionDenied);
        if (!Enum.IsDefined(category))
            return Result.Failure<IHistoryPolicyProvider>("历史类别无效。", errorCode: ErrorCodes.InvalidArgument);
        var selection = await _capabilities.SelectHistoryAsync(category, cancellationToken);
        if (!selection.IsSuccess)
            return Result.Failure<IHistoryPolicyProvider>(selection.Message, selection.ResultException, selection.ErrorCode);
        return Result.Success(_capabilities.Get<IHistoryPolicyProvider>(selection.Value!));
    }

    #endregion
}
