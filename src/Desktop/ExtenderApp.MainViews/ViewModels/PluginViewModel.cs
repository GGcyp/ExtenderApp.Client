using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.ViewModels;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.MainViews.ViewModels
{
    /// <summary>
    /// 展示已登记的插件和发现失败的原因，处理插件打开请求。
    /// </summary>
    public class PluginViewModle : ExtenderAppViewModel
    {
        /// <summary>
        /// 本次主动查询的最近活动。
        /// </summary>
        public IReadOnlyList<HistoryEntry> RecentItems { get; private set; } = [];

        /// <summary>
        /// 区分空结果、部分失败与拒绝访问。
        /// </summary>
        public string? RecentStatus { get; private set; }

        /// <summary>
        /// 仅用户请求时查询，首页初始化不加载业务插件。
        /// </summary>
        public AsyncRelayCommand RefreshRecent { get; }

        /// <summary>
        /// 选中的插件详情信息
        /// </summary>
        public PluginDetails? CurrentPluginDetails { get; set; }

        /// <summary>
        /// 插件仓库实例
        /// </summary>
        public ObservableCollection<PluginDetails>? PluginStore { get; set; }

        /// <summary>
        /// 获取可等待的插件打开命令。
        /// </summary>
        public AsyncRelayCommand<PluginDetails> OpenPluginCommand { get; }

        #region 插件管理

        /// <summary>
        /// 首页注入的宿主插件管理入口。
        /// </summary>
        private IPluginService? _plugins;

        /// <summary>
        /// 本次需要设置提供者的操作。
        /// </summary>
        public PluginCapabilityInfo? SelectedOperation { get; set; }

        /// <summary>
        /// 当前生效的插件列表列数。
        /// </summary>
        public int Columns => _plugins?.PluginColumns ?? 4;

        /// <summary>
        /// 当前选定插件的状态和发布者信息。
        /// </summary>
        public string SelectedStatus
        {
            get
            {
                if (_plugins == null || CurrentPluginDetails is not { } plugin)
                    return string.Empty;
                var source = _plugins.GetPublisherId(plugin.Id) is { } publisher
                    ? $"已验签 · {publisher}" : "未签名调试包 · 启停仅本次有效";
                return $"{(_plugins.IsPluginEnabled(plugin.Id) ? "已启用" : "不可用")} · {source}";
            }
        }

        /// <summary>
        /// 展示操作的已保存选择，不强制启动或切换提供者。
        /// </summary>
        public string ProviderStatus => SelectedOperation is not { } operation || _plugins == null ? string.Empty :
            _plugins.GetDefaultProvider(operation.ContractId, operation.Id) is { } id
                ? $"默认提供者：{_plugins.GetPluginDetails(id)?.Title ?? id}" : "未设置默认提供者";

        /// <summary>
        /// 最近一次保存结果。
        /// </summary>
        public string? ManagementStatus { get; private set; }

        /// <summary>
        /// 统一串行受理启停、默认提供者及首页显示变更。
        /// </summary>
        public AsyncRelayCommand<string> ManagePlugin { get; }

        /// <summary>
        /// 插件选择变化后选择其第一项操作。
        /// </summary>
        private void OnCurrentPluginDetailsChanged()
        {
            SelectedOperation = CurrentPluginDetails?.Capabilities.FirstOrDefault();
            ManagementStatus = null;
        }

        /// <summary>
        /// 根据用户指令保存当前选择，提交失败时仍展示上次已保存值。
        /// </summary>
        /// <param name="action">当前按钮指定的操作。</param>
        /// <returns>等待保存和界面刷新完成的任务。</returns>
        private async Task ManagePluginAsync(string? action)
        {
            if (_plugins == null || action == null)
                return;
            var plugin = CurrentPluginDetails;
            try
            {
                ManagementStatus = null;
                if (action is "more" or "less")
                {
                    await _plugins.SetPluginColumnsAsync(Math.Clamp(Columns + (action == "more" ? 1 : -1), 1, 4));
                    OnPropertyChanged(nameof(Columns));
                    return;
                }
                if (plugin == null)
                    return;
                switch (action)
                {
                    case "enable":
                        await _plugins.EnablePluginAsync(plugin.Id);
                        break;
                    case "disable":
                        if (System.Windows.MessageBox.Show($"停用「{plugin.Title}」将关闭页面并停止该插件的任务，是否继续？",
                            "停用插件", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question,
                            System.Windows.MessageBoxResult.No) != System.Windows.MessageBoxResult.Yes)
                            return;
                        await _plugins.DisablePluginAsync(plugin.Id);
                        break;
                    case "prefer" or "clear":
                        if (SelectedOperation is not { } operation || !plugin.Capabilities.Contains(operation))
                        {
                            ManagementStatus = "请先选择插件提供的操作。";
                            return;
                        }
                        await _plugins.SetDefaultProviderAsync(operation.ContractId, operation.Id,
                            action == "prefer" ? plugin.Id : null);
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                ManagementStatus = "已取消。";
            }
            catch (Exception error)
            {
                ManagementStatus = error.Message;
            }
            finally
            {
                OnPropertyChanged(nameof(SelectedStatus));
                OnPropertyChanged(nameof(ProviderStatus));
            }
        }

        #endregion

        /// <summary>
        /// 初始化插件列表打开、管理及最近活动命令。
        /// </summary>
        public PluginViewModle()
        {
            OpenPluginCommand = new(OpenPluginAsync);
            RefreshRecent = new(RefreshRecentAsync);
            ManagePlugin = new(ManagePluginAsync);
        }

        /// <summary>
        /// 获取插件目录及清单的错误说明。
        /// </summary>
        public string? DiscoveryErrors => GetRequiredService<IPluginService>().DiscoveryErrors;

        /// <summary>
        /// 注入首页所需服务并取得清单列表。
        /// </summary>
        /// <param name="serviceProvider">宿主服务提供者。</param>
        public override void Inject(IServiceProvider serviceProvider)
        {
            base.Inject(serviceProvider);
            _plugins = GetRequiredService<IPluginService>();
            PluginStore = new(_plugins.GetAllPlugins());
            CurrentPluginDetails = PluginStore.FirstOrDefault();
            OnPropertyChanged(nameof(Columns));
        }

        /// <summary>
        /// 按三类来源汇总最近活动，保留可用来源返回的部分结果。
        /// </summary>
        /// <param name="token">本次查询的取消信号。</param>
        /// <returns>更新首页展示的任务。</returns>
        private async Task RefreshRecentAsync(CancellationToken token)
        {
            RecentItems = [];
            RecentStatus = "正在查询最近活动…";
            try
            {
                var result = await GetRequiredService<IHistoryQueryService>().QueryAsync(
                    new HistoryQuery { Categories = [HistoryCategory.Browse, HistoryCategory.Watch, HistoryCategory.Download] }, token);
                if (!result.IsSuccess)
                {
                    RecentStatus = result.Message;
                    return;
                }
                var history = result.Value!;
                RecentItems = history.Items;
                RecentStatus = history.IsComplete
                    ? (RecentItems.Count == 0 ? "暂无记录" : null)
                    : string.Join("　", history.Sources.Where(pair => pair.Value != HistorySourceStatus.Success)
                        .Select(pair => (pair.Key switch
                        {
                            HistoryCategory.Browse => "浏览",
                            HistoryCategory.Watch => "观看",
                            _ => "下载"
                        }) + (pair.Value switch
                        {
                            HistorySourceStatus.Denied => "未获授权",
                            HistorySourceStatus.Unavailable => "来源不可用",
                            _ => "查询失败"
                        })));
            }
            catch (OperationCanceledException)
            {
                RecentStatus = "已取消查询";
            }
        }

        /// <summary>
        /// 等待插件就绪，在界面线程请求导航，打开失败时允许用户重试。
        /// </summary>
        /// <param name="details">要打开的插件详情。</param>
        /// <returns>表示插件加载和页面导航过程的任务。</returns>
        private async Task OpenPluginAsync(PluginDetails? details)
        {
            if (details == null)
                return;

            try
            {
                await GetRequiredService<IPluginService>().LoadPluginAsync(details.Id);
                await SwitchToMainThreadAsync();
                await GetRequiredService<INavigationService>().NavigateToPluginAsync(details.Id);
            }
            catch (OperationCanceledException)
            {
                // 插件停用或宿主退出时取消尚未交付的打开请求。
            }
            catch (Exception ex)
            {
                LogError(ex, $"打开插件 {details.Id} 失败。");
                System.Windows.MessageBox.Show(ex.Message, $"无法打开 {details.Title}");
            }
        }
    }
}
