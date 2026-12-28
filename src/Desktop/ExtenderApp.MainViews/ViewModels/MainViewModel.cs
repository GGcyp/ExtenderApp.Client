using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.ViewModels;
using CommunityToolkit.Mvvm.Input;

namespace ExtenderApp.MainViews.ViewModels
{
    /// <summary>
    /// 管理首页内容和宿主设置入口。
    /// </summary>
    public class MainViewModel : ExtenderAppViewModel
    {
        /// <summary>
        /// 当前视图接口
        /// </summary>
        public IViewModel? CurrentViewModel { get; set; }

        /// <summary>
        /// 打开宿主设置及权限管理。
        /// </summary>
        public RelayCommand OpenSettingsWindowCommand { get; }

        /// <summary>
        /// 为首页绑定宿主设置窗口。
        /// </summary>
        /// <param name="navigation">宿主导航服务。</param>
        public MainViewModel(MainViewNavigation navigation)
        {
            OpenSettingsWindowCommand = new(navigation.OpenSettingsWindow);
        }

        public override void Inject(IServiceProvider serviceProvider)
        {
            base.Inject(serviceProvider);
            CurrentViewModel = GetViewModel<PluginViewModle>();
        }
    }
}
