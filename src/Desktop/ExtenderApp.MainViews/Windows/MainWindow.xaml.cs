using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.MainViews.ViewModels;
using ExtenderApp.Views;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace ExtenderApp.MainViews.Views
{
    /// <summary>
    /// 承载首页并将关闭请求交给宿主的主窗口。
    /// </summary>
    public partial class MainWindow : ExtenderAppWindow, IMainWindow
    {
        /// <summary>
        /// 协调启动和退出的宿主服务。
        /// </summary>
        private readonly IHostLifecycleService _host;

        /// <summary>
        /// 初始化宿主主窗。
        /// </summary>
        /// <param name="messageService">界面消息服务。</param>
        /// <param name="host">宿主生命周期服务。</param>
        public MainWindow(IMessageService messageService, IHostLifecycleService host) : base(messageService)
        {
            _host = host;
            InitializeComponent();
        }

        #region 首页

        /// <summary>
        /// 等待首页完成首次呈现并检查操作条件。
        /// </summary>
        /// <param name="cancellationToken">启动取消令牌。</param>
        /// <returns>首页就绪任务。</returns>
        public async Task ShowHomeAsync(CancellationToken cancellationToken)
        {
            Application.Current.MainWindow = this;
            var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler onRendered = (_, _) => rendered.TrySetResult();
            ContentRendered += onRendered;
            try
            {
                Show();
                await rendered.Task.WaitAsync(cancellationToken);
                if (DataContext is not MainWindowViewModel { CurrentViewModel: MainViewModel home }
                    || !HasReadyHome(this, home))
                    throw new InvalidOperationException("主窗口首页尚不可用。");
            }
            finally
            {
                ContentRendered -= onRendered;
            }
        }

        /// <summary>
        /// 确认首页模板已生成可操作的视图且绑定当前首页模型。
        /// </summary>
        /// <param name="parent">当前可视节点。</param>
        /// <param name="home">本次就绪检查对应的首页模型。</param>
        /// <returns>是否已呈现可操作的首页。</returns>
        private static bool HasReadyHome(DependencyObject parent, MainViewModel home)
        {
            if (parent is MainView view)
                return view.IsLoaded && view.IsVisible && view.IsEnabled && ReferenceEquals(view.DataContext, home);

            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int index = 0; index < count; index++)
            {
                if (HasReadyHome(VisualTreeHelper.GetChild(parent, index), home))
                    return true;
            }
            return false;
        }

        #endregion

        #region 退出

        /// <summary>
        /// 在宿主收尾完成前阻止窗口被直接关闭。
        /// </summary>
        /// <param name="e">窗口关闭参数。</param>
        protected override async void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (_host.State == HostState.Stopped || e.Cancel)
                return;

            e.Cancel = true;
            try
            {
                await _host.RequestExitAsync();
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "退出失败", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 显示各插件报告的退出影响。
        /// </summary>
        /// <param name="summary">影响摘要。</param>
        /// <returns>是否确认退出。</returns>
        public bool ConfirmExit(string summary) =>
            MessageBox.Show(this, $"{summary}\n\n是否退出应用？", "确认退出", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

        /// <summary>
        /// 询问是否重试未完成阶段。
        /// </summary>
        /// <param name="failure">失败原因和状态。</param>
        /// <returns>是否重试。</returns>
        public bool RetryExit(string failure) =>
            MessageBox.Show(this, $"{failure}\n\n是否重试？选择“否”返回应用。", "退出未完成",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

        /// <summary>
        /// 提示仍需等待的工作。
        /// </summary>
        /// <param name="status">当前进度。</param>
        public void NotifySlowExit(string status) =>
            MessageBox.Show(this, $"{status}\n\n请继续等待，应用不会强制停止。", "退出仍在进行",
                MessageBoxButton.OK, MessageBoxImage.Information);

        #endregion

        /// <summary>
        /// 保留主窗口消息展示入口。
        /// </summary>
        /// <param name="message">消息内容。</param>
        /// <param name="horizontalAlignment">水平对齐方式。</param>
        /// <param name="verticalAlignment">垂直对齐方式。</param>
        /// <param name="messageThickness">消息边距。</param>
        public void DisplayMessageToMainWindow(string message,
            ExHorizontalAlignment horizontalAlignment,
            ExVerticalAlignment verticalAlignment,
            ExThickness messageThickness)
        {
            //ViewModel<MainWindowViewModel>()!.Model.ShowMessage(
            //    message,
            //    horizontalAlignment,
            //    verticalAlignment,
            //    messageThickness);
            //messageBehavior.ToggleVisibility();
            //messageFontBehavior.ToggleVisibility();
        }
    }
}
