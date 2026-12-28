using System.Windows.Controls;
using CommunityToolkit.Mvvm.Input;
using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.ViewModels;

namespace ExtenderApp.MainViews.ViewModels
{
    /// <summary>
    /// 主运行视图的视图模型，负责处理与主运行视图相关的逻辑和数据绑定。
    /// </summary>
    public class MainViewRunViewModel : ExtenderAppViewModel
    {
        private readonly MainViewNavigation _navigation;

        private IMainViewSettings? currentMainViewSettings;

        /// <summary>
        /// 命令属性，用于绑定到视图中的按钮，当按钮被点击时，将异步关闭插件页面。
        /// </summary>
        public AsyncRelayCommand ToMainViewCommand { get; set; }

        /// <summary>
        /// 打开设置视图的命令属性。
        /// </summary>
        public RelayCommand OpenSettingsWindowCommand { get; set; }

        public int ButtonHeight { get; set; }

        public IView? CurrentView { get; set; }

        /// <summary>
        /// 构造函数，初始化视图模型并设置依赖注入的实例。
        /// </summary>
        /// <param name="navigation">外壳导航服务。</param>
        public MainViewRunViewModel(MainViewNavigation navigation)
        {
            ToMainViewCommand = new(ToMainViewAsync);
            OpenSettingsWindowCommand = new(navigation.OpenSettingsWindow);

            ButtonHeight = 40;
            _navigation = navigation;
        }

        public override void Inject(IServiceProvider serviceProvider)
        {
            base.Inject(serviceProvider);
            var navigationService = GetService<INavigationService>();
            CurrentView = navigationService!.CurrentView;
            navigationService.CurrentViewChanged += NavigationService_CurrentViewChanged;
        }

        /// <summary>
        /// 解除旧页面绑定，关闭当前插件后切回首页。
        /// </summary>
        /// <param name="sender">导航服务。</param>
        /// <param name="e">视图变更通知。</param>
        private void NavigationService_CurrentViewChanged(object? sender, EventArgs e)
        {
            var navigation = sender as INavigationService;
            if (CurrentView is System.Windows.FrameworkElement oldView)
                oldView.DataContext = null;
            CurrentView = navigation?.CurrentView;
            if (CurrentView == null && ReferenceEquals(_navigation.CurrentViewModel, this))
                _navigation.NavigateToHome();
        }

        /// <summary>
        /// 设置按钮集合，包括一个返回主菜单的按钮，并根据插件详细信息设置顶部视图设置。
        /// </summary>
        /// <param name="collection">UIElementCollection 实例，表示要添加按钮的集合。</param>
        public void SetCollection(UIElementCollection collection)
        {
            if (currentMainViewSettings == null)
                return;

            currentMainViewSettings.TopSetting(collection);
        }

        /// <summary>
        /// 等待页面关闭，保留插件作用域和播放会话。
        /// </summary>
        /// <returns>返回首页的异步任务。</returns>
        private async Task ToMainViewAsync()
        {
            try
            {
                await GetRequiredService<INavigationService>().ClosePageAsync();
            }
            catch (Exception ex)
            {
                LogError(ex, "关闭插件页面失败。");
                System.Windows.MessageBox.Show(ex.Message, "无法关闭插件页面");
            }
        }
    }
}
