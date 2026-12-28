using ExtenderApp.Contracts;

namespace ExtenderApp.Abstract
{
    /// <summary>
    /// 主视图窗口接口
    /// </summary>
    public interface IMainWindow : IWindow
    {
        /// <summary>
        /// 显示主窗并等待首页首次呈现。
        /// </summary>
        /// <param name="cancellationToken">启动取消令牌。</param>
        /// <returns>首页就绪任务。</returns>
        Task ShowHomeAsync(CancellationToken cancellationToken);

        /// <summary>
        /// 是否允许用户操作主窗。
        /// </summary>
        bool IsEnabled { get; set; }

        /// <summary>
        /// 确认活动任务和未保存内容的退出影响。
        /// </summary>
        /// <param name="summary">退出影响。</param>
        /// <returns>用户是否确认退出。</returns>
        bool ConfirmExit(string summary);

        /// <summary>
        /// 提示收尾未完成。
        /// </summary>
        /// <param name="failure">失败原因和实际状态。</param>
        /// <returns>是否重试。</returns>
        bool RetryExit(string failure);

        /// <summary>
        /// 提示用户继续等待。
        /// </summary>
        /// <param name="status">尚未结束的工作。</param>
        void NotifySlowExit(string status);

        /// <summary>
        /// 绘制消息到主窗口
        /// </summary>
        /// <param name="message">消息内容</param>
        /// <param name="horizontalAlignment">水平对齐方式</param>
        /// <param name="verticalAlignment">垂直对齐方式</param>
        /// <param name="messageThickness">消息边距</param>
        void DisplayMessageToMainWindow(string message,
            ExHorizontalAlignment horizontalAlignment,
            ExVerticalAlignment verticalAlignment,
            ExThickness messageThickness);
    }
}
