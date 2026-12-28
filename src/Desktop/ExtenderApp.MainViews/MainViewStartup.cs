using ExtenderApp.Abstract;
using ExtenderApp.Abstract.View;
using ExtenderApp.Common;
using ExtenderApp.MainViews.Systems;
using ExtenderApp.MainViews.Themes;
using ExtenderApp.MainViews.ViewModels;
using ExtenderApp.MainViews.Views;
using ExtenderApp.MainViews.Windows;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;
using ExtenderApp.Views.CutsceneViews;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.MainViews
{
    /// <summary>
    /// 注册宿主窗口、页面及交互服务。
    /// </summary>
    internal class MainViewStartup : Startup
    {
        /// <summary>
        /// 注册外壳服务，运行区复用同一个导航订阅者。
        /// </summary>
        /// <param name="services">宿主服务集合。</param>
        public override void AddService(IServiceCollection services)
        {
            services.AddTransient<IStartupExecute, MainViewHostedService>();
            services.AddSingleton<IPluginViewResolver, PluginViewResolver>();
            services.AddSingleton<IClipboard, Clipboard_WPF>();
            services.AddTransient<CutsceneView>();
            services.AddView<IMainWindow, MainWindow, MainWindowViewModel>();
            services.AddViewModel<MainWindowViewModel>();

            services.AddViewModel<PluginViewModle>();

            services.AddView<IMainView, MainView, MainViewModel>();

            services.AddViewModel<MainViewModel>(ServiceLifetime.Singleton);
            services.AddViewModel<MainViewRunViewModel>(ServiceLifetime.Singleton);

            services.AddTransient<SettingsView>();
            services.AddTransient<SettingsViewModel>();
            services.AddSingleton<IAuthorizationPrompt, AuthorizationPrompt>();

            services.AddSingleton<MainViewNavigation>();
            AddThemeManager(services);
        }

        /// <summary>
        /// 为宿主注册通用视图程序集中的主题资源。
        /// </summary>
        /// <param name="services">宿主服务集合。</param>
        private static void AddThemeManager(IServiceCollection services)
        {
            var themeManager = new ThemeManager();
            themeManager.RegisterTheme("DarkTheme", "Themes/Global/DarkTheme.xaml");
            themeManager.RegisterTheme("LightTheme", "Themes/Global/LightTheme.xaml");
            services.AddSingleton<IThemeManager>(themeManager);
        }
    }
}
