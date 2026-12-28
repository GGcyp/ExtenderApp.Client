using System.IO;
using ExtenderApp.History.Contracts;
using ExtenderApp.FFmpegEngines;
using ExtenderApp.FFmpegEngines.Medias;
using ExtenderApp.Media.Models;
using ExtenderApp.Media.ViewModels;
using ExtenderApp.Media.Views;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Media
{
    /// <summary>
    /// Media 插件入口。
    /// </summary>
    [PluginProvider(typeof(Contracts.IMediaPlayer))]
    [PluginProvider(typeof(IWatchHistoryProvider))]
    [PluginProvider(typeof(IHistoryPolicyProvider))]
    internal class MediaStartup : IPlugin, IPluginView, IPluginBackup
    {
        /// <summary>
        /// 插件部署目录内的原生媒体库目录。
        /// </summary>
        private const string ffmpegFolderName = "ffmpegLibs";

        /// <summary>
        /// 获取插件主视图类型。
        /// </summary>
        public Type StartType => typeof(MediaMainView);

        /// <summary>
        /// 分别声明播放偏好和观看历史，不包括会话播放列表。
        /// </summary>
        /// <param name="registry">宿主备份范围登记入口。</param>
        public void ConfigureBackup(IBackupRegistry registry)
        {
            registry.Add<MediaSettingsData>("播放偏好", true);
            registry.Add<MediaHistoryData>("观看记录和进度", false);
        }

        /// <summary>
        /// 注册插件服务和视图。
        /// </summary>
        /// <param name="services">插件服务集合。</param>
        public void AddService(IServiceCollection services)
        {
            services.AddView<MediaMainView, MediaMainViewModel>();
            services.AddViewModel<MediaMainViewModel>();

            //FFmpegEngine
            AddFFmpegEngines(services);
            services.AddSingleton<MediaEngine>();
            services.AddSingleton<MediaPlaybackService>();
            services.AddSingleton<Contracts.IMediaPlayer>(provider => provider.GetRequiredService<MediaPlaybackService>());
            services.AddSingleton<IWatchHistoryProvider>(provider => provider.GetRequiredService<MediaPlaybackService>());
            services.AddSingleton<IHistoryPolicyProvider>(provider => provider.GetRequiredService<MediaPlaybackService>());
            services.AddSingleton<IPluginLifecycle>(provider => provider.GetRequiredService<MediaPlaybackService>());
        }

        /// <summary>
        /// 注册从当前插件部署目录加载原生库的 FFmpeg 引擎。
        /// </summary>
        /// <param name="services">插件服务集合。</param>
        /// <returns>已注册 FFmpeg 引擎的服务集合。</returns>
        private static IServiceCollection AddFFmpegEngines(IServiceCollection services)
        {
            services.AddSingleton((p) =>
            {
                var context = p.GetRequiredService<IPluginContext>();
                var ffmpegPath = Path.Combine(context.PluginDirectory, ffmpegFolderName);

                FFmpegEngine engine = new(ffmpegPath);

                return engine;
            });
            return services;
        }
    }
}
