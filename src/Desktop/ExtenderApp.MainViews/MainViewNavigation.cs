using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.MainViews.ViewModels;
using ExtenderApp.MainViews.Views;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.MainViews
{
    /// <summary>
    /// 提供主视图内的导航功能：按需通过依赖注入解析并切换目标 <see cref="IViewModel"/> 实例，
    /// 并通过 <see cref="NavigationEvent"/> 通知订阅方（通常是窗口层或容器视图模型）更新显示。
    /// </summary>
    public class MainViewNavigation
    {
        /// <summary>
        /// 服务提供者，用于按需解析视图模型实例。
        /// </summary>
        private readonly IServiceProvider _serviceProvider;

        /// <summary>
        /// 当前激活的视图模型（可为空）。
        /// </summary>
        public IViewModel? CurrentViewModel { get; set; }

        /// <summary>
        /// 导航通知事件：当发生导航（切换 <see cref="CurrentViewModel"/>）时调用，参数为目标 <see cref="IViewModel"/>（可为 null）。
        /// 建议订阅者在 UI 线程更新绑定的显示内容。
        /// </summary>
        public Action<IViewModel?>? NavigationEvent { get; set; }

        /// <summary>
        /// 使用指定的 <see cref="IServiceProvider"/> 初始化 <see cref="MainViewNavigation"/> 的新实例。
        /// </summary>
        /// <param name="serviceProvider">用于解析视图模型的服务提供者，不能为空。</param>
        /// <param name="navigation">通知宿主展示已创建插件页面的导航服务。</param>
        public MainViewNavigation(IServiceProvider serviceProvider, INavigationService navigation)
        {
            _serviceProvider = serviceProvider;
            navigation.CurrentViewChanged += (_, _) =>
            {
                if (navigation.CurrentView != null && CurrentViewModel is not MainViewRunViewModel)
                    NavigateToRun();
            };
        }

        /// <summary>
        /// 导航到由依赖注入容器解析的指定视图模型类型 <typeparamref name="T"/> 的实例，并触发 <see cref="NavigationEvent"/>。
        /// </summary>
        /// <typeparam name="T">要导航到的视图模型类型，必须实现 <see cref="IViewModel"/>。</typeparam>
        public void NavigateToView<T>() where T : IViewModel
        {
            var viewModel = _serviceProvider.GetRequiredService<T>();

            CurrentViewModel = viewModel;
            NavigationEvent?.Invoke(viewModel);
        }

        /// <summary>
        /// 展示当前插件页面，包括由能力调用打开的页面。
        /// </summary>
        private void NavigateToRun()
        {
            NavigateToView<MainViewRunViewModel>();
        }

        public void NavigateToHome()
        {
            NavigateToView<MainViewModel>();
        }

        /// <summary>
        /// 在主窗口上显示宿主设置，保留当前页面和插件作用域。
        /// </summary>
        public void OpenSettingsWindow()
        {
            using var scope = _serviceProvider.CreateScope();
            var services = scope.ServiceProvider;
            var view = services.GetRequiredService<SettingsView>();
            view.DataContext = services.GetRequiredService<SettingsViewModel>();
            var window = new Window
            {
                Title = "设置",
                Owner = (Window?)services.GetRequiredService<IMainWindowService>().CurrentMainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 760,
                Height = 520,
                MinWidth = 520,
                MinHeight = 320,
                ShowInTaskbar = false,
                Content = view
            };
            window.ShowDialog();
        }
    }
}
