using System.IO;
using System.Windows;
using ExtenderApp.Abstract;
using ExtenderApp.Torrents.Views;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Torrents.Contracts;
using ExtenderApp.Torrents.Models;
using MonoTorrent;
using MonoTorrent.Client;

namespace ExtenderApp.Torrents;

/// <summary>
/// 插件作用域内唯一的任务管理模型，按用户操作启动 MonoTorrent。
/// </summary>
internal sealed partial class TorrentModel : ITorrentService, IPluginLifecycle, IPluginExitGuard
{
    /// <summary>
    /// 宿主绑定的能力及身份。
    /// </summary>
    private readonly IPluginContext _context;

    /// <summary>
    /// 由宿主统一切换插件页面。
    /// </summary>
    private readonly INavigationService _navigation;

    /// <summary>
    /// 宿主按当前插件隔离的资料服务。
    /// </summary>
    private readonly IPluginDataStorage _storage;

    /// <summary>
    /// 宿主的无痕状态。
    /// </summary>
    private readonly IPrivacyContext _privacy;

    /// <summary>
    /// 按提交顺序变更任务、引擎和恢复资料。
    /// </summary>
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 任务的唯一运行集合。
    /// </summary>
    private readonly List<TorrentInfo> _tasks = [];

    /// <summary>
    /// 当前设置和新任务默认值。
    /// </summary>
    private TorrentSettingsData _settings = null!;

    /// <summary>
    /// 独立于运行任务的文件完成记录。
    /// </summary>
    private TorrentHistoryData _history = null!;

    /// <summary>
    /// 用户首次主动请求联网时创建的引擎。
    /// </summary>
    private ClientEngine? _engine;

    /// <summary>
    /// 控制任务统计和完成检查的生命周期。
    /// </summary>
    private readonly CancellationTokenSource _shutdown = new();

    /// <summary>
    /// 退出期间等待最后一次任务更新。
    /// </summary>
    private Task? _monitor;

    /// <summary>
    /// 尚未保存的任务变化。
    /// </summary>
    private bool _tasksChanged;

    /// <summary>
    /// 尚未保存的历史变化。
    /// </summary>
    private bool _historyChanged;

    internal string? SaveError { get; private set; }
    internal Guid? SelectedTask { get; set; }
    internal string PluginId => _context.PluginId;
    internal TorrentSettingsData Settings => _settings;
    private string Root => Path.Combine(UserDataDirectory.PluginsPath, PluginId);

    /// <summary>
    /// 绑定插件作用域服务，不启动网络。
    /// </summary>
    /// <param name="context">当前插件身份和能力。</param>
    /// <param name="storage">资料服务。</param>
    /// <param name="privacy">隐私状态。</param>
    /// <param name="navigation">桌面导航服务。</param>
    public TorrentModel(IPluginContext context, IPluginDataStorage storage, IPrivacyContext privacy, INavigationService navigation)
    {
        _navigation = navigation;
        _context = context;
        _storage = storage;
        _privacy = privacy;
    }

    #region 启停与存储

    /// <summary>
    /// 只恢复任务描述，旧下载和做种意图均等待显式恢复。
    /// </summary>
    /// <param name="cancellationToken">启动取消令牌。</param>
    /// <returns>资料加载任务。</returns>
    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        _settings = await LoadAsync<TorrentSettingsData>(cancellationToken);
        _history = await LoadAsync<TorrentHistoryData>(cancellationToken);
        var data = await LoadAsync<TorrentTasksData>(cancellationToken);
        foreach (var task in data.Tasks)
            _tasks.Add(new(task));
        ExpireHistory();
    }

    /// <summary>
    /// 报告当前运行中的任务和重启影响，不在询问时停止传输。
    /// </summary>
    /// <param name="cancellationToken">取消本次检查的令牌。</param>
    /// <returns>活动任务、必要保存与重启影响。</returns>
    public async ValueTask<PluginExitCheckResult> CheckExitAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            int running = _tasks.Count(t => t.Manager?.State is TorrentState.Downloading or TorrentState.Seeding or
                TorrentState.Hashing or TorrentState.Starting);
            return new(running > 0 ? $"{running} 个下载或做种任务" : null, SaveError,
                running > 0 ? "退出时停止传输并保存任务，重启后需手动继续。" : null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 停止实际传输，可靠提交后才释放引擎。
    /// </summary>
    /// <param name="cancellationToken">停止取消令牌。</param>
    /// <returns>收尾任务，失败可重试。</returns>
    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        _shutdown.Cancel();
        if (_monitor != null)
            await _monitor;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (var item in _tasks)
            {
                if (item.Manager is not { } manager)
                    continue;
                _tasksChanged |= item.Accumulate();
                await manager.StopAsync();
                _tasksChanged |= item.Accumulate();
            }
            await SaveAsync(cancellationToken);
            _engine?.Dispose();
            _engine = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 读取独立资料根，只在明确不存在时初始化。
    /// </summary>
    /// <typeparam name="T">具备用途的根类型。</typeparam>
    /// <param name="token">读取取消令牌。</param>
    /// <returns>按用途读取的资料或首次使用的默认值。</returns>
    private async ValueTask<T> LoadAsync<T>(CancellationToken token) where T : class, IDataRoot, new()
    {
        var result = await _storage.LoadAsync<T>(T.Purpose, token);
        if (result.IsSuccess && result.Value != null)
            return result.Value;
        if (result.ErrorCode == StorageErrorCodes.StorageNotFound)
            return new T();
        throw new IOException(result.Message, result.ResultException);
    }

    /// <summary>
    /// 分别提交任务参数和文件完成记录，不保存运行时对象。
    /// </summary>
    /// <param name="token">提交前的取消令牌。</param>
    /// <returns>保存任务。</returns>
    private async Task SaveAsync(CancellationToken token)
    {
        if (_tasksChanged)
        {
            var data = new TorrentTasksData { Tasks = _tasks.Select(t => t.Data).ToList() };
            var result = await _storage.SaveAsync(TorrentTasksData.Purpose, data, token);
            if (!result.IsSuccess)
                throw new IOException(result.Message, result.ResultException);
            _tasksChanged = false;
        }
        if (_historyChanged)
        {
            var result = await _storage.SaveAsync(TorrentHistoryData.Purpose, _history, token);
            if (!result.IsSuccess)
                throw new IOException(result.Message, result.ResultException);
            _historyChanged = false;
        }
        SaveError = null;
    }

    /// <summary>
    /// 计算受理任务独立的标准种子文件路径。
    /// </summary>
    /// <param name="id">任务标识。</param>
    /// <returns>完整路径。</returns>
    private string MetadataPath(Guid id) => Path.Combine(Root, "metadata", $"{id:D}.torrent");

    /// <summary>
    /// 验证并创建插件专用目录，拒绝重解析点。
    /// </summary>
    /// <param name="folder">固定的插件资料子目录。</param>
    /// <returns>已核验的完整路径。</returns>
    private string PrepareFolder(string folder)
    {
        UserDataDirectory.CheckDirectory(UserDataDirectory.RootPath, true);
        UserDataDirectory.CheckDirectory(UserDataDirectory.PluginsPath, true);
        UserDataDirectory.CheckDirectory(Root, true);
        var path = Path.Combine(Root, folder);
        UserDataDirectory.CheckDirectory(path, true);
        return path;
    }

    /// <summary>
    /// 按需创建引擎，全部缓存位于本插件目录。
    /// </summary>
    /// <returns>本次运行的下载引擎。</returns>
    private ClientEngine GetEngine() => _engine ??= new ClientEngine(new EngineSettingsBuilder
    {
        CacheDirectory = PrepareFolder("engine"),
        MaximumDownloadRate = _settings.MaximumDownloadRate,
        MaximumUploadRate = _settings.MaximumUploadRate,
        AutoSaveLoadFastResume = true,
        UsePartialFiles = false
    }.ToSettings());

    #endregion

    /// <summary>
    /// 保存用户提交的下载设置，仅限速直接应用到当前引擎。
    /// </summary>
    /// <param name="draft">当前页面提交的设置草稿。</param>
    /// <returns>设置提交结果。</returns>
    internal async Task<Result> SaveSettingsAsync(TorrentSettingsData draft)
    {
        if (!draft.IsValidForStorage() ||
            draft.DefaultDownloadDirectory is { } path && !Directory.Exists(path))
            return Result.Failure("请检查限速、下载目录、做种限制和 Tracker 地址。", errorCode: ErrorCodes.InvalidArgument);

        await _gate.WaitAsync();
        try
        {
            draft.HistoryEnabled = _settings.HistoryEnabled;
            draft.HistoryRetentionDays = _settings.HistoryRetentionDays;
            var result = await _storage.SaveAsync(TorrentSettingsData.Purpose, draft);
            if (!result.IsSuccess)
                return result;
            _settings = draft;
            if (_engine != null)
            {
                var engineSettings = new EngineSettingsBuilder(_engine.Settings)
                {
                    MaximumDownloadRate = draft.MaximumDownloadRate,
                    MaximumUploadRate = draft.MaximumUploadRate
                };
                await _engine.UpdateSettingsAsync(engineSettings.ToSettings());
            }
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    #region 种子与受理

    /// <summary>
    /// 复用离线解析入口，将取得的元数据交给桌面添加页面。
    /// </summary>
    /// <param name="source">经宿主授权的本机种子路径。</param>
    /// <param name="cancellationToken">本次交接取消令牌。</param>
    /// <returns>显示结果，不创建下载任务。</returns>
    public async ValueTask<Result> PreviewAsync(string source, CancellationToken cancellationToken = default)
    {
        var metadata = await GetMetadataAsync(source, cancellationToken);
        if (!metadata.IsSuccess)
            return (Result)metadata;
        cancellationToken.ThrowIfCancellationRequested();
        return await Application.Current.Dispatcher.InvokeAsync(async () =>
        {
            if (!await _navigation.NavigateToPluginAsync(PluginId) || _navigation.CurrentView is not TorrentMainView view)
                return Result.Failure("无法打开下载页面。", errorCode: "torrents.page_unavailable");
            cancellationToken.ThrowIfCancellationRequested();
            return view.ShowPreview(source, metadata.Value!);
        }).Task.Unwrap();
    }

    /// <summary>
    /// 本机读取标准种子，不启动传输。
    /// </summary>
    /// <param name="source">已授权的本机种子路径。</param>
    /// <param name="cancellationToken">读取取消令牌。</param>
    /// <returns>文件列表与种子摘要。</returns>
    public async ValueTask<Result<TorrentMetadata>> GetMetadataAsync(string source, CancellationToken cancellationToken = default)
    {
        if (!Path.IsPathFullyQualified(source) || new Uri(source).IsUnc)
            return Result.Failure<TorrentMetadata>("请选择本机种子文件。", errorCode: ErrorCodes.InvalidArgument);
        var bytes = await File.ReadAllBytesAsync(source, cancellationToken);
        return Result.Success(Describe(await Torrent.LoadAsync(bytes.AsMemory())));
    }

    /// <summary>
    /// 仅在用户确认联网后获取可取消的磁力预览，释放任务不创建下载。
    /// </summary>
    /// <param name="source">用户输入的磁力链接。</param>
    /// <param name="token">取消本次联网的令牌。</param>
    /// <returns>标准种子内容，供页面预览和确认使用。</returns>
    internal async Task<byte[]> PreviewMagnetAsync(string source, CancellationToken token)
    {
        if (!MagnetLink.TryParse(source, out var magnet))
            throw new InvalidDataException("磁力链接无效。");
        await _gate.WaitAsync(token);
        ClientEngine engine;
        try
        {
            engine = GetEngine();
        }
        finally
        {
            _gate.Release();
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _shutdown.Token);
        var bytes = await engine.DownloadMetadataAsync(magnet, linked.Token);
        return bytes.ToArray();
    }

    /// <summary>
    /// 生成不含引擎对象的种子描述。
    /// </summary>
    /// <param name="torrent">已解析的种子。</param>
    /// <returns>可供选择的元数据。</returns>
    internal static TorrentMetadata Describe(Torrent torrent) =>
        new(torrent.InfoHashes.V1OrV2.ToHex(), torrent.Name, torrent.Size, torrent.Files.Select((f, index) =>
            new TorrentFileInfo(index, f.Path, f.Length)).ToArray());

    /// <summary>
    /// 重新读取已授权的文件，防止预览后源文件被替换。
    /// </summary>
    /// <param name="request">确认的任务参数。</param>
    /// <param name="cancellationToken">受理前的取消令牌。</param>
    /// <returns>本次受理的任务标识。</returns>
    public async ValueTask<Result<PluginTaskId>> AddAsync(AddTorrentRequest request, CancellationToken cancellationToken = default)
    {
        if (request == null || request.Files == null || !Path.IsPathFullyQualified(request.Source) || new Uri(request.Source).IsUnc)
            return Result.Failure<PluginTaskId>("请选择本机种子文件。", errorCode: ErrorCodes.InvalidArgument);
        request = request with { Files = new(request.Files) };
        var bytes = await File.ReadAllBytesAsync(request.Source, cancellationToken);
        return await AcceptAsync(request, bytes, cancellationToken);
    }

    /// <summary>
    /// 先核对摘要、落盘种子和任务参数，再按已确认的选择启动。
    /// </summary>
    /// <param name="request">已确认的任务参数。</param>
    /// <param name="bytes">本次确认的标准种子内容。</param>
    /// <param name="token">受理前的取消令牌。</param>
    /// <returns>原始完整任务标识或受理失败原因。</returns>
    internal async Task<Result<PluginTaskId>> AcceptAsync(AddTorrentRequest request, byte[] bytes, CancellationToken token)
    {
        var torrent = await Torrent.LoadAsync(bytes.AsMemory());
        var hash = torrent.InfoHashes.V1OrV2.ToHex();
        if (request.TaskId.PluginId != PluginId || request.TaskId.TaskId == Guid.Empty || request.InfoHash != hash ||
            !Path.IsPathFullyQualified(request.DownloadDirectory) || request.Files is not { Count: > 0 } ||
            request.Files.Any(f => (uint)f.Key >= torrent.Files.Count || !Enum.IsDefined(f.Value)) ||
            !TorrentSettingsData.IsValidSeeding(request.SeedingMode, request.SeedingTimeLimitMinutes, request.SeedingRatioLimit))
            return Result.Failure<PluginTaskId>("下载参数无效或种子已变化。", errorCode: ErrorCodes.InvalidArgument);
        await _gate.WaitAsync(token);
        try
        {
            if (_tasks.Find(t => t.Data.TaskId == request.TaskId.TaskId) is { } existing &&
                !string.Equals(existing.Data.InfoHash, hash, StringComparison.OrdinalIgnoreCase))
                return Result.Failure<PluginTaskId>("任务标识已被其他下载占用。", errorCode: "torrents.task_conflict");
            if (_tasks.Find(t => string.Equals(t.Data.InfoHash, hash, StringComparison.OrdinalIgnoreCase)) is { } duplicate)
            {
                SelectedTask = duplicate.Data.TaskId;
                return Result.Failure<PluginTaskId>("已定位既有任务，未重复提交。", errorCode: "torrents.duplicate");
            }
            var data = new TorrentTaskData
            {
                TaskId = request.TaskId.TaskId, Source = request.Source, InfoHash = hash,
                DownloadDirectory = Path.GetFullPath(request.DownloadDirectory), CreatedTimeUtc = DateTimeOffset.UtcNow,
                Intent = TorrentTaskIntent.Download, Files = request.Files.Select(f =>
                    new TorrentTaskFileData { FileIndex = f.Key, Priority = f.Value }).ToList(),
                SeedingMode = request.SeedingMode, SeedingTimeLimitMinutes = request.SeedingTimeLimitMinutes,
                SeedingRatioLimit = request.SeedingRatioLimit,
                ExtraTrackers = _settings.ExtraTrackersEnabled ? [.. _settings.ExtraTrackers] : []
            };
            ValidatePaths(torrent, data, false);
            PrepareFolder("metadata");
            string path = MetadataPath(data.TaskId);
            var item = new TorrentInfo(data);
            await SaveMetadataAsync(path, bytes, token);
            bool committed = false;
            try
            {
                var snapshot = new TorrentTasksData { Tasks = _tasks.Select(t => t.Data).Append(data).ToList() };
                var saved = await _storage.SaveAsync(TorrentTasksData.Purpose, snapshot, token);
                if (!saved.IsSuccess)
                    return Result.Failure<PluginTaskId>(saved.Message, saved.ResultException, saved.ErrorCode);
                committed = true;
            }
            finally
            {
                if (!committed)
                    File.Delete(path);
            }
            _tasks.Add(item);
            _tasksChanged = false;
            SelectedTask = data.TaskId;
            try
            {
                await StartTransferAsync(item, torrent, false);
            }
            catch (Exception error)
            {
                item.Failure = error.Message;
            }
            return Result.Success(request.TaskId);
        }
        finally
        {
            _gate.Release();
        }
    }

    #endregion
}
