using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 一份资料或一组同类文件的宿主限定范围。
/// </summary>
/// <param name="Option">展示和选择信息。</param>
/// <param name="Owner">宿主绑定的资料归属。</param>
/// <param name="Path">资料文件或受限定的目录。</param>
/// <param name="IsRoot">是否为带应用文件头的业务资料。</param>
/// <param name="Process">结构化资料的校验与提交入口，原格式文件为空。</param>
internal sealed record BackupSource(BackupOption Option, string Owner, string Path, bool IsRoot,
    Func<Stream, bool, RestoreItem?, CancellationToken, Task>? Process);

/// <summary>
/// 记录宿主资料和插件声明，普通备份只保留脱离插件作用域的文件信息。
/// </summary>
internal sealed class BackupCatalog
{
    /// <summary>
    /// 本次核对后可参与备份和恢复的资料。
    /// </summary>
    internal Dictionary<string, BackupSource> Sources { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 不能参与本次备份的项目。
    /// </summary>
    internal List<string> Omitted { get; } = [];

    /// <summary>
    /// 登记宿主资料，授权记录始终排除。
    /// </summary>
    /// <param name="storage">宿主私有存储。</param>
    /// <param name="host">恢复后接收已提交资料的宿主。</param>
    internal BackupCatalog(PluginDataStorage storage, PluginService host)
    {
        var registry = new BackupRegistry(UserDataDirectory.HostId, storage, Sources, host);
        registry.Add<PluginStateData>("插件启停选择", true);
        registry.Add<HostPreferencesData>("默认提供者与界面偏好", true);
    }
}

/// <summary>
/// 将插件声明限定到其实际资料目录。
/// </summary>
/// <param name="owner">宿主登记的所有者。</param>
/// <param name="storage">当前作用域的资料存储。</param>
/// <param name="sources">本次声明的输出集合。</param>
/// <param name="host">仅宿主私有资料需要同步更新内存状态。</param>
internal sealed class BackupRegistry(string owner, PluginDataStorage storage, Dictionary<string, BackupSource> sources,
    PluginService? host = null)
    : IBackupRegistry
{
    /// <summary>
    /// 登记资料用途，保留根类型校验方法。
    /// </summary>
    /// <typeparam name="T">版本化根类型。</typeparam>
    /// <param name="title">展示名称。</param>
    /// <param name="includeByDefault">是否默认选入。</param>
    public void Add<T>(string title, bool includeByDefault = false) where T : IDataRoot
    {
        string purpose = T.Purpose;
        if (purpose is "permissions" or "credentials" or "keys")
            throw new InvalidOperationException("不能备份安全凭据或授权记录。");
        string path = DataStoragePath.Resolve(owner, purpose) ?? throw new InvalidOperationException("备份用途无效。");
        string id = $"{owner}/{purpose}.dat";
        sources.Add(id, new BackupSource(new BackupOption(id, title, includeByDefault), owner, path, true,
            (stream, restore, expected, token) => restore && host != null
                ? host.RestoreHostAsync<T>(stream, expected!, token)
                : storage.ProcessBackupAsync<T>(stream, restore, expected, token)));
    }

    /// <summary>
    /// 登记标准种子文件。
    /// </summary>
    public void AddTorrentMetadata() => AddFolder("metadata", "BT 标准种子");

    /// <summary>
    /// 登记引擎续传文件。
    /// </summary>
    public void AddEngineRecovery() => AddFolder("engine/fastresume", "BT 引擎续传资料");

    /// <summary>
    /// 只允许 BT 插件登记固定的原格式目录。
    /// </summary>
    /// <param name="folder">相对于 BT 资料目录的固定位置。</param>
    /// <param name="title">选项说明。</param>
    private void AddFolder(string folder, string title)
    {
        if (owner != "extenderapp.torrents")
            throw new InvalidOperationException("只有 BT 下载插件可以登记种子及续传资料。");
        string id = $"{owner}/{folder}";
        sources.Add(id, new BackupSource(new BackupOption(id, title, false), owner,
            Path.GetFullPath(folder, DataStoragePath.GetOwnerDirectory(owner)), false, null));
    }
}

/// <summary>
/// 经插件管理服务取得备份期间有效的作用域。
/// </summary>
internal partial class PluginService
{
    /// <summary>
    /// 与用户偏好和启停操作串行提交，避免恢复后继续从旧内存快照写回。
    /// 插件启用资格仍由下次启动验证签名和发布者后决定。
    /// </summary>
    /// <typeparam name="T">已登记的宿主资料类型。</typeparam>
    /// <param name="source">已核对文件摘要的归档内容。</param>
    /// <param name="expected">已确认的目标状态。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>资料提交并发布后的任务。</returns>
    internal async Task RestoreHostAsync<T>(Stream source, RestoreItem expected, CancellationToken token)
        where T : IDataRoot
    {
        await _updates.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (IsShuttingDown)
                throw new OperationCanceledException("宿主正在退出。");
            var data = await Storage.ProcessBackupAsync<T>(source, true, expected, token).ConfigureAwait(false);
            if (data is PluginStateData state)
                _choices = state;
            else if (data is HostPreferencesData preferences)
                _preferences = preferences;
        }
        finally
        {
            _updates.Release();
        }
    }

    /// <summary>
    /// 读取备份范围时只持有当前插件的短期引用，不让 ZIP 压缩或用户原件读写延迟停用。
    /// </summary>
    /// <param name="storage">宿主资料服务。</param>
    /// <param name="token">操作取消令牌。</param>
    /// <param name="selected">创建时只读取已选插件，列出范围时为空。</param>
    /// <returns>不持有插件实例和校验委托的资料目录。</returns>
    internal async Task<BackupCatalog> OpenBackupCatalogAsync(PluginDataStorage storage, CancellationToken token,
        string[]? selected = null)
    {
        var catalog = new BackupCatalog(storage, this);
        foreach (var runtime in _plugins.Values)
        {
            token.ThrowIfCancellationRequested();
            string id = runtime.Details.Id;
            if (selected != null && !selected.Any(name => name.StartsWith(id + "/", StringComparison.Ordinal)))
            {
                catalog.Omitted.Add($"{id} 未选择");
                continue;
            }
            if (!runtime.IsAvailable)
            {
                catalog.Omitted.Add($"{id} 未启用");
                continue;
            }
            try
            {
                await WithBackupSourcesAsync(id, false, (sources, current) =>
                {
                    foreach (var pair in sources)
                    {
                        current.ThrowIfCancellationRequested();
                        catalog.Sources.Add(pair.Key, pair.Value with { Process = null });
                    }
                    return Task.CompletedTask;
                }, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && !IsShuttingDown && ex is not OutOfMemoryException)
            {
                catalog.Omitted.Add($"{id} 无法读取备份声明（{ex.GetType().Name}）");
            }
        }
        return catalog;
    }

    /// <summary>
    /// 只为本次处理的插件取得声明，回调不能在作用域释放后继续持有校验委托。
    /// </summary>
    /// <param name="id">清单对应的本机插件标识。</param>
    /// <param name="restore">预览或执行恢复时要求插件未启动。</param>
    /// <param name="work">当前插件范围内的处理方法。</param>
    /// <param name="token">用户取消令牌。</param>
    /// <returns>当前插件操作及清理结束的任务。</returns>
    internal Task WithBackupSourcesAsync(string id, bool restore,
        Func<Dictionary<string, BackupSource>, CancellationToken, Task> work, CancellationToken token)
    {
        lock (_plugins)
        {
            if (IsShuttingDown)
                throw new OperationCanceledException("宿主正在退出。");
            if (!_plugins.TryGetValue(id, out var runtime) || !runtime.IsAvailable)
                throw new InvalidOperationException("本机没有对应的已启用插件。");
            return runtime.WithBackupAsync(_mainLifetimeScope, restore, (entry, data, current) =>
            {
                var sources = new Dictionary<string, BackupSource>(StringComparer.Ordinal);
                entry.ConfigureBackup(new BackupRegistry(id, data, sources));
                current.ThrowIfCancellationRequested();
                return work(sources, current);
            }, token);
        }
    }
}
