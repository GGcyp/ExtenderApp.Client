using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Communication;

namespace ExtenderApp.Services;

/// <summary>
/// 管理完成认证的活动连接，不保存网关任务状态或离线能力副本。
/// </summary>
internal partial class PluginService
{
    /// <summary>
    /// 每个远端提供者在独立连接上登记同名操作，避免覆盖其他提供者。
    /// </summary>
    private readonly Dictionary<(Guid Node, string Provider), NodeCapabilityService> _nodes = [];

    /// <summary>
    /// 在已完成双向身份核对和提供者选择后接管连接，连接失效即移除作用域。
    /// </summary>
    /// <param name="selectedNode">用户选定的目标节点。</param>
    /// <param name="authenticatedNode">认证过程核实的对端标识。</param>
    /// <param name="provider">远端已绑定的提供者。</param>
    /// <param name="transport">已认证、尚未启动消息循环的独占传输流。</param>
    /// <param name="exportCaller">按操作取得经过认证的调用方引用。</param>
    /// <param name="authorize">宿主针对实际调用身份及任务的授权入口。</param>
    /// <returns>本次连接的完整生命周期，不包含重连或重放。</returns>
    internal async Task RunNodeScopeAsync(Guid selectedNode, Guid authenticatedNode, string provider,
        AuthenticatedTransport transport, Func<string, string?> exportCaller,
        Func<Guid, string, PluginTaskId, CancellationToken, ValueTask<bool>> authorize)
    {
        var key = (authenticatedNode, provider);
        NodeCapabilityService scope;
        try
        {
            if (selectedNode != authenticatedNode || authenticatedNode == Guid.Empty)
                throw new UnauthorizedAccessException("网关身份与选定节点不一致。");
            lock (_nodes)
            {
                _hostLifetime.Token.ThrowIfCancellationRequested();
                if (_nodes.ContainsKey(key))
                    throw new InvalidOperationException("该节点上的提供者已有活动连接。");
                scope = new(this, authenticatedNode, provider, transport, exportCaller, authorize);
                _nodes.Add(key, scope);
            }
        }
        catch
        {
            await transport.Stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        try
        {
            await scope.Ready.ConfigureAwait(false);
            await scope.Completion.ConfigureAwait(false);
        }
        finally
        {
            lock (_nodes)
                _nodes.Remove(key);
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 只允许查找原节点与原提供者，不回退到本机或其他节点。
    /// </summary>
    /// <param name="node">目标节点。</param>
    /// <param name="provider">任务归属插件。</param>
    /// <returns>绑定该目标的活动入口，未连接时为空。</returns>
    internal ICapabilityService? GetNodeScope(Guid node, string provider)
    {
        lock (_nodes)
            return _nodes.TryGetValue((node, provider), out var scope) && scope.Ready.IsCompletedSuccessfully && !scope.Completion.IsCompleted
                ? scope : null;
    }

    /// <summary>
    /// 退出时仅关闭本机连接，不终止网关上已受理的任务。
    /// </summary>
    /// <returns>全部活动连接关闭任务。</returns>
    private async Task CloseNodeScopesAsync()
    {
        NodeCapabilityService[] active;
        lock (_nodes)
            active = _nodes.Values.ToArray();
        await Task.WhenAll(active.Select(scope => scope.DisposeAsync().AsTask())).ConfigureAwait(false);
    }
}
