using ExtenderApp.Torrents.Models;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;
using ExtenderApp.Torrents.Contracts;
using ExtenderApp.Torrents.ViewModels;
using ExtenderApp.Torrents.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Torrents;

/// <summary>
/// 把下载引擎的生命周期绑定到插件作用域。
/// </summary>
[PluginProvider(typeof(ITorrentService))]
[PluginProvider(typeof(IDownloadHistoryProvider))]
[PluginProvider(typeof(IHistoryPolicyProvider))]
internal sealed class TorrentStartup : IPlugin, IPluginView, IPluginBackup
{
    public Type StartType => typeof(TorrentMainView);

    /// <summary>
    /// 声明设置、独立历史和恢复资料，不备份用户下载目录。
    /// </summary>
    /// <param name="registry">宿主备份范围登记入口。</param>
    public void ConfigureBackup(IBackupRegistry registry)
    {
        registry.Add<TorrentSettingsData>("下载设置", true);
        registry.Add<TorrentTasksData>("任务与文件选择", false);
        registry.Add<TorrentHistoryData>("下载完成记录", false);
        registry.AddTorrentMetadata();
        registry.AddEngineRecovery();
    }

    /// <summary>
    /// 页面与各能力共用同一任务模型。
    /// </summary>
    /// <param name="services">插件作用域的服务集合。</param>
    public void AddService(IServiceCollection services)
    {
        services.AddView<TorrentMainView, TorrentMainViewModel>();
        services.AddViewModel<TorrentMainViewModel>();
        services.AddSingleton<TorrentModel>();
        services.AddSingleton<IPluginExitGuard>(p => p.GetRequiredService<TorrentModel>());
        services.AddSingleton<IPluginLifecycle>(p => p.GetRequiredService<TorrentModel>());
        services.AddSingleton<ITorrentService>(p => p.GetRequiredService<TorrentModel>());
        services.AddSingleton<IDownloadHistoryProvider>(p => p.GetRequiredService<TorrentModel>());
        services.AddSingleton<IHistoryPolicyProvider>(p => p.GetRequiredService<TorrentModel>());
    }
}
