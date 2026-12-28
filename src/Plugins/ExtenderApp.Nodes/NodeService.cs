using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;
using ExtenderApp.Serialization.Contracts;
using ExtenderApp.Torrents.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Nodes;

/// <summary>
/// 节点管理按用户启用选择加载。登记不触发连接或授予权限。
/// </summary>
internal sealed class NodesStartup : IPlugin, IPluginView, IPluginBackup
{
    /// <summary>
    /// 管理地址仅允许手动勾选，恢复不会重建认证关系。
    /// </summary>
    /// <param name="registry">备份声明入口。</param>
    public void ConfigureBackup(IBackupRegistry registry) =>
        registry.Add<NodesData>("节点管理地址");

    public Type StartType => typeof(NodesView);

    /// <summary>
    /// 注册本机节点资料和受宿主连接范围限制的操作。
    /// </summary>
    /// <param name="services">本插件的服务集合。</param>
    public void AddService(IServiceCollection services)
    {
        services.AddSingleton<NodeService>();
        services.AddSingleton<INodeService>(provider => provider.GetRequiredService<NodeService>());
        services.AddSingleton<IPluginLifecycle>(provider => provider.GetRequiredService<NodeService>());
        services.AddTransient<NodesView>();
    }
}

/// <summary>
/// 只保存网关生成的节点标识及其管理地址，不记录远端任务、凭据和在线状态。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class NodesData : IDataRoot
{
    public static string Purpose => "nodes";

    /// <summary>
    /// 仅接受有效网关身份和不含用户凭据的连接地址。
    /// </summary>
    /// <returns>所有管理记录通过校验时返回真。</returns>
    public bool IsValidForStorage() => Addresses != null &&
        Addresses.All(pair => pair.Key != Guid.Empty && NodeService.ValidAddress(pair.Value));

    [BinaryMember(1, IsRequired = true)]
    public Dictionary<Guid, string> Addresses { get; set; } = [];
}

/// <summary>
/// 节点管理的本机入口，状态仅反映当前认证连接。
/// </summary>
internal interface INodeService
{
    IReadOnlyDictionary<Guid, string> Addresses { get; }

    /// <summary>
    /// 修改本机管理记录，移除记录不影响网关任务。
    /// </summary>
    /// <param name="node">网关标识。</param>
    /// <param name="address">要登记的地址，空引用表示移除。</param>
    /// <param name="token">提交前取消。</param>
    /// <returns>本机资料提交结果。</returns>
    ValueTask<Result> UpdateAsync(Guid node, string? address, CancellationToken token);

    /// <summary>
    /// 判断指定提供者是否存在已经核验的活动连接。
    /// </summary>
    /// <param name="node">目标节点。</param>
    /// <param name="provider">原任务提供者。</param>
    /// <returns>连接可用时返回真。</returns>
    bool IsConnected(Guid node, string provider);

    /// <summary>
    /// 在原节点查看任务。
    /// </summary>
    /// <param name="node">原节点。</param>
    /// <param name="task">完整任务标识。</param>
    /// <param name="token">本地等待取消信号。</param>
    /// <returns>远端任务状态。</returns>
    ValueTask<Result<TorrentTaskInfo>> QueryAsync(Guid node, PluginTaskId task, CancellationToken token);

    /// <summary>
    /// 提交明确的业务取消请求，不在连接恢复时重试。
    /// </summary>
    /// <param name="node">原节点。</param>
    /// <param name="task">完整任务标识。</param>
    /// <param name="token">本地等待取消信号。</param>
    /// <returns>原节点响应。</returns>
    ValueTask<Result> CancelAsync(Guid node, PluginTaskId task, CancellationToken token);
}

/// <summary>
/// 通过宿主已核验的节点作用域访问提供者，不依据地址推断身份。
/// </summary>
/// <param name="storage">节点管理插件资料入口。</param>
/// <param name="resolve">宿主按原节点和提供者查找活动连接的入口。</param>
internal sealed class NodeService(IPluginDataStorage storage, Func<Guid, string, ICapabilityService?> resolve)
    : INodeService, IPluginLifecycle
{
    /// <summary>
    /// 最近一次成功提交的节点登记。
    /// </summary>
    private NodesData _data = new();

    public IReadOnlyDictionary<Guid, string> Addresses => _data.Addresses;

    /// <summary>
    /// 只在明确没有登记文件时使用空目录。
    /// </summary>
    /// <param name="cancellationToken">启动取消信号。</param>
    /// <returns>读取操作。</returns>
    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        var result = await storage.LoadAsync<NodesData>(NodesData.Purpose, cancellationToken);
        if (result.IsSuccess && result.Value?.IsValidForStorage() == true)
            _data = result.Value;
        else if (result.ErrorCode != StorageErrorCodes.StorageNotFound)
            throw new InvalidOperationException(result.Message ?? "节点登记资料损坏，已保留原件。");
    }

    /// <summary>
    /// 停止本机页面，不改变远端任务状态。
    /// </summary>
    /// <param name="cancellationToken">停用信号。</param>
    /// <returns>已完成的本地收尾。</returns>
    public ValueTask StopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

    /// <summary>
    /// 只允许不含凭据的主机和端口。
    /// </summary>
    /// <param name="address">管理地址。</param>
    /// <returns>具有明确主机和有效端口时返回真。</returns>
    internal static bool ValidAddress(string address) =>
        !string.IsNullOrWhiteSpace(address) && Uri.TryCreate("tcp://" + address, UriKind.Absolute, out var uri) &&
        uri.Port > 0 && uri.UserInfo.Length == 0 && uri.PathAndQuery == "/" &&
        uri.Fragment.Length == 0 && !address.Any(char.IsControl);

    /// <summary>
    /// 先保存候选目录，写入失败时保留原管理记录。
    /// </summary>
    /// <param name="node">节点标识。</param>
    /// <param name="address">连接地址或表示移除的空引用。</param>
    /// <param name="token">提交取消信号。</param>
    /// <returns>提交结果。</returns>
    public async ValueTask<Result> UpdateAsync(Guid node, string? address, CancellationToken token)
    {
        if (node == Guid.Empty || address != null && !ValidAddress(address))
            return Result.Failure("请输入有效节点标识及主机和端口。", errorCode: ErrorCodes.InvalidArgument);
        var next = new NodesData { Addresses = new(_data.Addresses) };
        if (address != null)
            next.Addresses[node] = address;
        else if (!next.Addresses.Remove(node))
            return Result.Failure("该节点未登记。", errorCode: ErrorCodes.InvalidArgument);
        var write = await storage.SaveAsync(NodesData.Purpose, next, token);
        if (write.IsSuccess)
            _data = next;
        return write;
    }

    /// <summary>
    /// 查询当前连接，不触发重连。
    /// </summary>
    /// <param name="node">目标节点。</param>
    /// <param name="provider">原提供者。</param>
    /// <returns>已登记且有活动连接时返回真。</returns>
    public bool IsConnected(Guid node, string provider) =>
        Addresses.ContainsKey(node) && resolve(node, provider) != null;

    /// <summary>
    /// 查询原节点、原提供者的任务快照。
    /// </summary>
    /// <param name="node">执行节点。</param>
    /// <param name="task">原任务标识。</param>
    /// <param name="token">取消本地等待。</param>
    /// <returns>本次查询结果。</returns>
    public ValueTask<Result<TorrentTaskInfo>> QueryAsync(Guid node, PluginTaskId task, CancellationToken token) =>
        Addresses.ContainsKey(node) && resolve(node, task.PluginId) is { } scope
            ? scope.Get<ITorrentService>(task.PluginId).GetStatusAsync(task, token)
            : Result.Failure<TorrentTaskInfo>("原节点尚未连接。", errorCode: "communication.closed");

    /// <summary>
    /// 仅向指定执行节点提交一次取消操作。
    /// </summary>
    /// <param name="node">执行节点。</param>
    /// <param name="task">原任务标识。</param>
    /// <param name="token">取消本地等待。</param>
    /// <returns>本次取消请求结果。</returns>
    public ValueTask<Result> CancelAsync(Guid node, PluginTaskId task, CancellationToken token) =>
        Addresses.ContainsKey(node) && resolve(node, task.PluginId) is { } scope
            ? scope.Get<ITorrentService>(task.PluginId).CancelAsync(task, token)
            : Result.Failure("原节点尚未连接。", errorCode: "communication.closed");
}
