using Autofac;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 由宿主读取和提交启用决定、默认提供者及首页偏好。
/// </summary>
internal partial class PluginService
{
    /// <summary>
    /// 串行处理用户变更，避免并发请求基于同一旧记录提交。
    /// </summary>
    private readonly SemaphoreSlim _updates = new(1, 1);

    /// <summary>
    /// 用户明确做出的启停选择，卸载后仍保留。
    /// </summary>
    private PluginStateData? _choices;

    /// <summary>
    /// 最近一次完整读取或提交的偏好，仅在成功后整体替换。
    /// </summary>
    private volatile HostPreferencesData? _preferences;

    /// <summary>
    /// 由宿主根容器绑定的资料入口。
    /// </summary>
    private PluginDataStorage Storage => _mainLifetimeScope.Resolve<PluginDataStorage>();

    #region 资料读取与校验

    /// <summary>
    /// 核对发行身份和插件标识，拒绝同一组合的重复决定。
    /// </summary>
    /// <param name="state">读取的启用记录。</param>
    /// <returns>记录是否完整且唯一。</returns>
    internal static bool ValidatePluginState(PluginStateData? state) =>
        state?.Entries != null && state.Entries.TrueForAll(item => item != null &&
            PluginInfo.IsValidId(item.PluginId) && !string.IsNullOrWhiteSpace(item.PublisherId)) &&
        !state.Entries.GroupBy(item => (item.PublisherId, item.PluginId)).Any(group => group.Count() > 1);

    /// <summary>
    /// 核对首页显示范围和操作唯一性，不因提供者临时缺失而删除偏好。
    /// </summary>
    /// <param name="preferences">待核对的偏好。</param>
    /// <returns>记录是否有效。</returns>
    internal static bool ValidatePreferences(HostPreferencesData? preferences) =>
        preferences?.Entries != null && preferences.PluginColumns is >= 1 and <= 4 &&
        preferences.Entries.TrueForAll(item => item != null && PluginInfo.IsValidId(item.PluginId) &&
            !string.IsNullOrWhiteSpace(item.ContractId) && !string.IsNullOrWhiteSpace(item.OperationId)) &&
        !preferences.Entries.GroupBy(item => (item.ContractId, item.OperationId)).Any(group => group.Count() > 1);

    /// <summary>
    /// 仅在明确不存在时创建默认偏好，失败保留原件并停止偏好写入。
    /// </summary>
    /// <param name="token">宿主启动取消信号。</param>
    /// <returns>需要显示的读取错误，成功时为空。</returns>
    private async Task<string?> LoadPreferencesAsync(CancellationToken token)
    {
        var result = await Storage.LoadAsync<HostPreferencesData>(HostPreferencesData.Purpose, token);
        if (result.ErrorCode == StorageErrorCodes.StorageNotFound)
            _preferences = new HostPreferencesData();
        else if (result.IsSuccess && ValidatePreferences(result.Value))
            _preferences = result.Value;
        else
            return "默认提供者和界面偏好读取失败，已暂停偏好修改，请恢复 providers.dat。";
        return null;
    }

    #endregion

    #region 启用与停用

    /// <summary>
    /// 查询当前是否具备按需运行资格。
    /// </summary>
    /// <param name="pluginId">已登记插件标识。</param>
    /// <returns>可按需运行时返回真。</returns>
    public bool IsPluginEnabled(string pluginId) => _plugins[pluginId].IsAvailable;

    /// <summary>
    /// 取得签名核对后的稳定发行身份。
    /// </summary>
    /// <param name="pluginId">已登记插件标识。</param>
    /// <returns>正式发行的发布者标识，调试包为空。</returns>
    public string? GetPublisherId(string pluginId) => _plugins[pluginId].PublisherId;

    /// <summary>
    /// 在变更队列内保存正式插件的显式选择。未签名开发包不能继承或写入正式发布者记录。
    /// </summary>
    /// <param name="runtime">已经校验的目标插件。</param>
    /// <param name="enabled">用户明确选择的启用状态。</param>
    /// <param name="token">提交前的取消信号。</param>
    /// <returns>选择持久化任务。</returns>
    private async Task SaveChoiceAsync(PluginRuntime runtime, bool enabled, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_shutdown != null)
            throw new InvalidOperationException("宿主正在退出。");
        if (runtime.PublisherId is not { } publisher)
            return;
        var id = runtime.Details.Id;
        var previous = _choices!.Entries.Find(item => item.PublisherId == publisher && item.PluginId == id);
        if (previous?.Enabled == enabled)
            return;
        var pending = new PluginStateData { Entries = [.. _choices.Entries] };
        if (previous != null)
            pending.Entries.Remove(previous);
        pending.Entries.Add(new PluginStateEntryData { PublisherId = publisher, PluginId = id, Enabled = enabled });
        var result = await Storage.SaveAsync(PluginStateData.Purpose, pending, token);
        if (!result.IsSuccess)
            throw new IOException($"未保存插件启停选择。{result.Message}", result.ResultException);
        _choices = pending;
    }

    #endregion

    #region 默认提供者与界面偏好

    /// <summary>
    /// 读取操作的已保存选择，匹配时另行核对插件是否可用。
    /// </summary>
    /// <param name="contractId">契约标识。</param>
    /// <param name="operationId">操作标识。</param>
    /// <returns>已保存的提供者标识，未选定时为空。</returns>
    public string? GetDefaultProvider(string contractId, string operationId)
    {
        if (_preferences is not { } preferences)
            return null;
        foreach (var item in preferences.Entries)
            if (item.ContractId == contractId && item.OperationId == operationId)
                return item.PluginId;
        return null;
    }

    /// <summary>
    /// 读取首页列数，偏好受损时仍允许使用原四列布局进入恢复入口。
    /// </summary>
    public int PluginColumns => _preferences?.PluginColumns ?? 4;

    /// <summary>
    /// 设置或清除一项操作的默认提供者，禁止登记无效或停用的插件。
    /// </summary>
    /// <param name="contractId">契约标识。</param>
    /// <param name="operationId">操作标识。</param>
    /// <param name="pluginId">选定插件，空值表示清除。</param>
    /// <param name="cancellationToken">提交前的取消信号。</param>
    /// <returns>保存偏好的任务。</returns>
    public Task SetDefaultProviderAsync(string contractId, string operationId, string? pluginId,
        CancellationToken cancellationToken = default) => UpdatePreferencesAsync(current =>
    {
        if (pluginId != null && (!_plugins.TryGetValue(pluginId, out var runtime) || !runtime.IsAvailable ||
            !runtime.Details.Capabilities.Any(operation => operation.ContractId == contractId && operation.Id == operationId)))
            throw new InvalidOperationException("该插件当前不可用或未提供选定操作。");
        if (GetDefaultProvider(contractId, operationId) == pluginId)
            return current;
        var pending = new HostPreferencesData { PluginColumns = current.PluginColumns, Entries = [.. current.Entries] };
        pending.Entries.RemoveAll(item => item.ContractId == contractId && item.OperationId == operationId);
        if (pluginId != null)
            pending.Entries.Add(new DefaultProviderData { ContractId = contractId, OperationId = operationId, PluginId = pluginId });
        return pending;
    }, cancellationToken);

    /// <summary>
    /// 提交用户选择的首页布局。
    /// </summary>
    /// <param name="columns">每行显示列数。</param>
    /// <param name="cancellationToken">提交前的取消信号。</param>
    /// <returns>保存偏好的任务。</returns>
    public Task SetPluginColumnsAsync(int columns, CancellationToken cancellationToken = default)
    {
        if (columns is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(columns));
        return UpdatePreferencesAsync(current => current.PluginColumns == columns ? current :
            new HostPreferencesData { PluginColumns = columns, Entries = current.Entries }, cancellationToken);
    }

    /// <summary>
    /// 串行提交偏好，根据最近一次已提交记录生成候选快照。
    /// </summary>
    /// <param name="update">基于当前偏好计算变更。</param>
    /// <param name="token">提交前的取消信号。</param>
    /// <returns>提交和发布变更的任务。</returns>
    private async Task UpdatePreferencesAsync(Func<HostPreferencesData, HostPreferencesData> update, CancellationToken token)
    {
        await _updates.WaitAsync(token);
        try
        {
            if (_shutdown != null)
                throw new InvalidOperationException("宿主正在退出。");
            var current = _preferences ?? throw new InvalidOperationException("宿主偏好读取失败，请先恢复原件。");
            var pending = update(current);
            if (ReferenceEquals(current, pending))
                return;
            var result = await Storage.SaveAsync(HostPreferencesData.Purpose, pending, token);
            if (!result.IsSuccess)
                throw new IOException($"未保存宿主偏好。{result.Message}", result.ResultException);
            _preferences = pending;
        }
        finally
        {
            _updates.Release();
        }
    }

    #endregion
}
