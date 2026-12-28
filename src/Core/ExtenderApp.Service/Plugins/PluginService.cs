using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using Autofac;
using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Contracts;
using Microsoft.Extensions.Logging;

namespace ExtenderApp.Services
{
    /// <summary>
    /// 从清单发现插件及公开能力，按需加载插件入口。
    /// </summary>
    internal partial class PluginService : IPluginService, IPluginBindingRegistry
    {
        /// <summary>
        /// 按稳定标识登记的插件，发现完成后不再改变集合。
        /// </summary>
        private readonly Dictionary<string, PluginRuntime> _plugins = new(StringComparer.Ordinal);

        /// <summary>
        /// 主作用域范围
        /// </summary>
        private readonly ILifetimeScope _mainLifetimeScope;

        /// <summary>
        /// 宿主退出时统一等待的任务，失败后保留至重试或用户返回应用。
        /// </summary>
        private volatile Task? _shutdown;

        /// <summary>
        /// 宿主是否已停止接收新请求及事件。
        /// </summary>
        internal bool IsShuttingDown => _shutdown != null;

        /// <summary>
        /// 获取需要在首页显示的清单错误。
        /// </summary>
        public string? DiscoveryErrors { get; private set; }

        /// <summary>
        /// 创建单例服务并登记公开契约，插件发现由宿主启动流程触发。
        /// </summary>
        /// <param name="logger">记录清单错误的日志服务。</param>
        /// <param name="lifetimeScope">宿主根作用域。</param>
        /// <param name="authorization">调用授权服务。</param>
        /// <param name="prompt">宿主选择入口。</param>
        /// <param name="dispatcher">界面调度服务。</param>
        /// <param name="eventLogger">事件投递日志。</param>
        public PluginService(ILogger<IPluginService> logger, ILifetimeScope lifetimeScope,
            AuthorizationService authorization, IAuthorizationPrompt prompt,
            IDispatcherService dispatcher, ILogger<PluginEventBus> eventLogger)
        {
            _mainLifetimeScope = lifetimeScope;
            Logger = logger;
            Authorization = authorization;
            _prompt = prompt;
            Events = new PluginEventBus(this, authorization, dispatcher, eventLogger);
            ExtenderApp.History.Contracts.Generated.PluginBindings.Register(this);
            ExtenderApp.Media.Contracts.Generated.PluginBindings.Register(this);
            ExtenderApp.Torrents.Contracts.Generated.PluginBindings.Register(this);
            UserCapabilities = new CapabilityService(this, null,
                authorization.BeginSession(CallerType.User, "user", _hostLifetime.Token));
        }

        #region 插件发现

        /// <summary>
        /// 由宿主启动流程调用一次，在后台扫描并登记插件清单。
        /// </summary>
        /// <param name="cancellationToken">宿主启动取消令牌。</param>
        /// <returns>完成清单登记和错误汇总的任务。</returns>
        internal Task InitializeAsync(CancellationToken cancellationToken) =>
            Task.Run(async () =>
            {
                string? authorizationError = await Authorization.InitializeAsync(cancellationToken);
                var preferencesError = await LoadPreferencesAsync(cancellationToken);
                var state = await Storage.LoadAsync<PluginStateData>(PluginStateData.Purpose, cancellationToken);
                _choices = state.ErrorCode == StorageErrorCodes.StorageNotFound ? new PluginStateData() :
                    state.IsSuccess && ValidatePluginState(state.Value) ? state.Value : null;
                var discovery = _choices != null ? DiscoverPlugins(ProgramDirectory.PluginPath, cancellationToken) :
                    "插件启用记录读取失败，已暂停插件登记，请恢复 plugins.dat。";
                string[] errors = [authorizationError ?? "", preferencesError ?? "", discovery ?? ""];
                var message = string.Join(Environment.NewLine, errors.Where(error => error.Length != 0));
                DiscoveryErrors = message.Length == 0 ? null : message;
                if (DiscoveryErrors != null)
                    Logger.LogWarning("插件发现或授权初始化未完整完成，已登记 {Count} 个插件。", _plugins.Count);
            }, cancellationToken);

        /// <summary>
        /// 根据稳定标识查询已登记的插件。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <returns>匹配的插件详情，未找到时返回空引用。</returns>
        public PluginDetails? GetPluginDetails(string pluginId) =>
            _plugins.GetValueOrDefault(pluginId)?.Details;

        /// <summary>
        /// 从清单查询提供指定操作的插件。
        /// </summary>
        /// <param name="capabilityId">操作的稳定标识。</param>
        /// <returns>声明该操作的所有已登记插件。</returns>
        public IEnumerable<PluginDetails> GetCapabilityProviders(string capabilityId) =>
            GetAllPlugins().Where(plugin => plugin.Capabilities.Any(operation => operation.Id == capabilityId));

        /// <summary>
        /// 获取首次发现时登记的插件，不重新扫描目录。
        /// </summary>
        /// <returns>所有已登记插件。</returns>
        public IEnumerable<PluginDetails> GetAllPlugins() => _plugins.Values.Select(runtime => runtime.Details);

        /// <summary>
        /// 先按稳定标识汇总所有清单，再登记没有冲突且支持启动的插件。
        /// </summary>
        /// <param name="root">宿主插件目录。</param>
        /// <param name="cancellationToken">宿主启动取消令牌。</param>
        /// <returns>供首页展示的错误信息，没有错误时返回空引用。</returns>
        private string? DiscoverPlugins(string root, CancellationToken cancellationToken)
        {
            string[] directories;
            try
            {
                directories = Directory.GetDirectories(root);
            }
            catch (DirectoryNotFoundException)
            {
                // 首次启动可以尚未安装任何插件，无需在部署目录创建空文件夹。
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"{root}：{ex.Message}";
            }

            var errors = new StringBuilder();
            foreach (var group in ReadManifests(directories, errors, cancellationToken).GroupBy(item => item.Id, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (group.Count() > 1)
                {
                    errors.AppendLine($"插件 Id={group.Key} 冲突，以下目录的包均未登记：");
                    foreach (var duplicate in group)
                        errors.AppendLine($"  {duplicate.Directory}");
                    continue;
                }

                var candidate = group.First();
                if (candidate.Details is not { } plugin)
                    continue;
                if (plugin.RunMode != PluginRunMode.InProcess)
                    errors.AppendLine($"{plugin.PluginFolderPath}（{plugin.Id}）：暂不支持 RunMode={plugin.RunMode}。");
                else if (!File.Exists(Path.Combine(plugin.PluginFolderPath!, plugin.StartupDll!)))
                    errors.AppendLine($"{plugin.PluginFolderPath}（{plugin.Id}）：找不到 Startup 指定的入口文件 {plugin.StartupDll}。");
                else
                {
                    var choice = _choices!.Entries.Find(item =>
                        item.PluginId == plugin.Id && item.PublisherId == candidate.Signature.PublisherId);
                    _plugins.Add(plugin.Id, new PluginRuntime(plugin, candidate.Signature,
                        choice?.Enabled ?? IsBundledPlugin(plugin)));
                }
            }
            return errors.Length == 0 ? null : errors.ToString().TrimEnd();
        }

        /// <summary>
        /// 逐目录识别插件标识并校验发行清单，保留能识别归属的无效包参与冲突判断。
        /// </summary>
        /// <param name="directories">待扫描的插件目录。</param>
        /// <param name="errors">本次发现的错误说明。</param>
        /// <param name="cancellationToken">宿主启动取消令牌。</param>
        /// <returns>有效标识、包目录和通过校验的插件详情，校验失败时详情为空。</returns>
        private static IEnumerable<(string Id, string Directory, PluginDetails? Details,
            (string? PublisherId, string? Digest) Signature)> ReadManifests(
            string[] directories, StringBuilder errors, CancellationToken cancellationToken)
        {
            var options = new JsonSerializerOptions
            {
                AllowDuplicateProperties = false,
                Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
            };
            foreach (var directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? id = null;
                PluginDetails? details = null;
                (string? PublisherId, string? Digest) signature = default;
                try
                {
                    var bytes = File.ReadAllBytes(Path.Combine(directory, ProgramDirectory.PLUGININITENAME));
                    using var document = JsonDocument.Parse(bytes);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object ||
                        !root.TryGetProperty(nameof(PluginInfo.Id), out var field) || field.ValueKind != JsonValueKind.String)
                        throw new InvalidDataException("清单缺少字符串字段 Id。");
                    id = field.GetString();
                    var info = root.Deserialize<PluginInfo>(options);
                    info.Validate(DesktopPluginInfo.ManifestVersion, DesktopPluginInfo.HostContractVersion);
                    var desktop = root.Deserialize<DesktopPluginInfo>(options);
                    desktop.Validate();
                    var candidate = new PluginDetails(info, desktop, directory);
                    signature = PluginSignature.Verify(candidate, bytes, cancellationToken);
                    details = candidate;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                    InvalidDataException or InvalidOperationException or CryptographicException or FormatException or
                    ArgumentException or NotSupportedException)
                {
                    if (!PluginInfo.IsValidId(id))
                    {
                        errors.AppendLine($"{directory}：{ex.Message}");
                        continue;
                    }
                    errors.AppendLine($"{directory}（{id}）：{ex.Message}");
                }
                yield return (id!, directory, details, signature);
            }
        }

        /// <summary>
        /// 按本版随包插件的标识和部署位置确定初始启用状态。
        /// </summary>
        /// <param name="plugin">已登记的插件详情。</param>
        /// <returns>标识、入口和目录均符合当前随包配置时返回真。</returns>
        private static bool IsBundledPlugin(PluginDetails plugin)
        {
            var name = plugin.Id switch
            {
                "extenderapp.media" => "ExtenderApp.Media",
                "extenderapp.filemanager" => "ExtenderApp.FileManager",
                "extenderapp.torrents" => "ExtenderApp.Torrents",
                "extenderapp.assistant" => "ExtenderApp.Assistant",
                _ => null
            };
            return name != null &&
                   string.Equals(Path.GetFileName(plugin.PluginFolderPath), name, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(plugin.StartupDll, name + ".dll", StringComparison.OrdinalIgnoreCase);
        }

        #endregion

        /// <summary>
        /// 按稳定标识启动插件，复用正在启动或已就绪的实例。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <param name="cancellationToken">当前请求的取消令牌。</param>
        /// <returns>等待本次启动的任务。</returns>
        public Task LoadPluginAsync(string pluginId, CancellationToken cancellationToken = default)
        {
            lock (_plugins)
            {
                if (_shutdown != null)
                    throw new OperationCanceledException("宿主正在退出。");
                return _plugins[pluginId].LoadAsync(_mainLifetimeScope, cancellationToken);
            }
        }

        /// <summary>
        /// 恢复插件的按需启动资格。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <param name="cancellationToken">保存前的取消信号。</param>
        /// <returns>保存用户选择并恢复按需运行资格的任务。</returns>
        public async Task EnablePluginAsync(string pluginId, CancellationToken cancellationToken = default)
        {
            await _updates.WaitAsync(cancellationToken);
            try
            {
                var runtime = _plugins[pluginId];
                runtime.CheckCanEnable();
                await SaveChoiceAsync(runtime, true, cancellationToken);
                runtime.Enable();
            }
            finally
            {
                _updates.Release();
            }
        }

        /// <summary>
        /// 受理指定插件的停用请求，事件回调不等待插件收尾。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <param name="cancellationToken">受理后只取消当前调用方的等待。</param>
        /// <returns>事件回调内在受理后完成，其他调用在共享收尾结束后完成。</returns>
        public async Task DisablePluginAsync(string pluginId, CancellationToken cancellationToken = default)
        {
            Task stopping;
            bool started;
            await _updates.WaitAsync(cancellationToken);
            try
            {
                var runtime = _plugins[pluginId];
                await SaveChoiceAsync(runtime, false, cancellationToken);
                stopping = runtime.StopAsync(_mainLifetimeScope, true, out started);
            }
            finally
            {
                _updates.Release();
            }
            if (!PluginEventBus.IsDelivering())
                await stopping.WaitAsync(cancellationToken);
            else if (started)
                _ = ObserveDeferredStopAsync(pluginId, stopping);
        }

        /// <summary>
        /// 记录由事件回调发起的停用失败，保留原任务供其他调用方等待。
        /// </summary>
        /// <param name="pluginId">停用目标的稳定标识。</param>
        /// <param name="stopping">该插件本次共享收尾任务。</param>
        /// <returns>收尾结果观察完成的任务。</returns>
        private async Task ObserveDeferredStopAsync(string pluginId, Task stopping)
        {
            try
            {
                await stopping.ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Logger.LogError(error, "事件回调请求停用插件 {PluginId}，后续收尾失败。", pluginId);
            }
        }

        #region 宿主退出

        /// <summary>
        /// 汇总运行中插件报告的退出影响，保留插件登记顺序。
        /// </summary>
        /// <param name="cancellationToken">本次退出检查的取消信号。</param>
        /// <returns>需要展示给用户的退出提示。</returns>
        internal async Task<IReadOnlyList<PluginExitCheckResult>> CheckExitAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var checks = _plugins.Values.Where(plugin => plugin.IsRunning)
                .Select(plugin => Task.Run(() => plugin.CheckExitAsync(cancellationToken), cancellationToken));
            var results = await Task.WhenAll(checks).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return results.OfType<PluginExitCheckResult>().ToArray();
        }

        /// <summary>
        /// 汇总插件实际运行及收尾状态，供等待提示和失败处理使用。
        /// </summary>
        /// <param name="checks">本次退出前取得的影响说明。</param>
        /// <returns>各插件当前状态说明。</returns>
        internal string GetShutdownStatus(IReadOnlyList<PluginExitCheckResult>? checks = null) =>
            string.Join(Environment.NewLine, _plugins.Values.Select(plugin => plugin.GetShutdownStatus(checks)));

        /// <summary>
        /// 用户选择返回应用时重新开放请求，保留各插件当前状态。
        /// </summary>
        internal void ResumeAfterFailedShutdown()
        {
            lock (_plugins)
            {
                if (_shutdown is { IsFaulted: true })
                    _shutdown = null;
            }
        }

        /// <summary>
        /// 拒绝新请求，重复退出请求共用同一次收尾，失败后仅重试未完成项。
        /// </summary>
        /// <param name="cancellationToken">受理后只取消当前调用方的等待。</param>
        /// <returns>所有插件的收尾任务。</returns>
        public Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            lock (_plugins)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (PluginEventBus.IsDelivering())
                    throw new InvalidOperationException("事件回调不能等待宿主退出。");
                if (_shutdown == null || _shutdown.IsFaulted)
                    _shutdown = StopAllCoreAsync();
                return _shutdown.WaitAsync(cancellationToken);
            }
        }

        /// <summary>
        /// 并发停止各插件并汇总全部失败，等待宿主资料读写结束后关闭会话。
        /// </summary>
        /// <returns>等待全部停止尝试结束的任务。</returns>
        private async Task StopAllCoreAsync()
        {
            await Task.Yield();
            await _updates.WaitAsync();
            _updates.Release();
            var stopping = Task.WhenAll(_plugins.Values.Select(plugin => plugin.StopAsync(_mainLifetimeScope, false, out _)));
            try
            {
                await stopping;
            }
            catch when (stopping.Exception != null)
            {
                throw stopping.Exception.Flatten();
            }
            await _mainLifetimeScope.Resolve<DataFileStorage>().DrainAsync(UserDataDirectory.HostId);
            await _hostLifetime.CancelAsync();
            await CloseNodeScopesAsync();
        }

        #endregion

        /// <summary>
        /// 在退出门禁内登记页面操作，覆盖解析、交付及未交付页面的清理。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <param name="token">插件停用时取消的运行期令牌。</param>
        /// <returns>由导航流程在结束时解除操作登记的运行实例。</returns>
        internal PluginRuntime BeginPageOperation(string pluginId, out CancellationToken token)
        {
            lock (_plugins)
            {
                if (_shutdown != null)
                    throw new OperationCanceledException("宿主正在退出。");
                var runtime = _plugins[pluginId];
                token = runtime.EnterOperation();
                return runtime;
            }
        }

        /// <summary>
        /// 仅当宿主和目标插件仍允许交付时更新页面引用。
        /// </summary>
        /// <param name="runtime">正在处理页面请求的运行实例。</param>
        /// <param name="publish">写入导航字段的委托，复用页面时为空。</param>
        /// <returns>页面是否仍可交付。</returns>
        internal bool TryPublishPage(PluginRuntime runtime, Action? publish)
        {
            lock (_plugins)
                return _shutdown == null && runtime.TryPublishPage(publish);
        }
    }
}
