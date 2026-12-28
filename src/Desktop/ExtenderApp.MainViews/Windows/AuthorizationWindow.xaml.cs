using System.Windows;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.MainViews.Windows;

/// <summary>
/// 为本次操作选择提供者或确认实际调用方、资源及许可期限。
/// </summary>
internal partial class AuthorizationWindow : Window
{
    /// <summary>
    /// 用户明确选择的许可，关闭窗口或取消均视为拒绝。
    /// </summary>
    public (AuthorizationDecision Decision, AuthorizationDuration Duration) Decision { get; private set; } =
        (AuthorizationDecision.Denied, AuthorizationDuration.Once);

    /// <summary>
    /// 获取用户确认的目标插件标识。
    /// </summary>
    public string? SelectedPluginId { get; private set; }

    #region 窗口初始化

    /// <summary>
    /// 初始化本次请求的提供者选择窗口。
    /// </summary>
    /// <param name="capabilityId">待执行的操作标识。</param>
    /// <param name="candidates">可供用户选择的插件详情。</param>
    public AuthorizationWindow(string capabilityId, IReadOnlyList<PluginDetails> candidates)
    {
        InitializeComponent();
        Title = "选择插件";
        heading.Text = $"选择执行 {capabilityId} 的插件";
        details.Visibility = session.Visibility = persistent.Visibility = Visibility.Collapsed;
        providers.Visibility = Visibility.Visible;
        providers.ItemsSource = candidates;
        cancel.Content = "取消";
        confirm.Content = "使用所选插件";
        confirm.IsEnabled = false;
        expiry.Text = "选择仅对本次请求有效。执行前仍需核对授权。";
    }

    /// <summary>
    /// 初始化本次授权确认窗口。
    /// </summary>
    /// <param name="request">待用户确认的请求。</param>
    public AuthorizationWindow(AuthorizationRequest request)
    {
        InitializeComponent();
        DataContext = request;
        if (request.Permission == PluginPermissions.HistoryClear)
        {
            Title = "清除历史记录";
            (heading.Text, expiry.Text) = request.Resource switch
            {
                nameof(HistoryCategory.Watch) => ("确定清除全部视频观看记录吗？", "关联的续播位置也会清除。视频文件、播放列表和当前播放会话将保留。"),
                nameof(HistoryCategory.Download) => ("确定清除全部已完成下载记录吗？", "下载文件、未完成任务和续传数据将保留。"),
                nameof(HistoryCategory.Browse) => ("确定清除全部文件浏览记录吗？", "原始文件和目录将保留。"),
                _ => throw new ArgumentOutOfRangeException(nameof(request))
            };
            session.Visibility = Visibility.Collapsed;
            cancel.Content = "取消";
            confirm.Content = "确认清除";
            return;
        }

        expiry.Text = request.CanAllowSession
            ? "长期决定在重启后仍有效，可在权限管理中撤销。会话许可在本次调用会话结束后失效。"
            : "此操作需要逐次确认，许可仅对本次请求有效。";
    }

    #endregion

    #region 用户选择

    /// <summary>
    /// 仅在用户选中插件后允许确认选择。
    /// </summary>
    /// <param name="sender">候选插件列表。</param>
    /// <param name="e">选择变化事件。</param>
    private void ProviderChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        confirm.IsEnabled = providers.SelectedItem is PluginDetails;

    /// <summary>
    /// 确认选中的提供者或仅允许当前请求一次。
    /// </summary>
    /// <param name="sender">确认按钮。</param>
    /// <param name="e">单击事件。</param>
    private void Confirm(object sender, RoutedEventArgs e)
    {
        if (providers.Visibility == Visibility.Visible)
        {
            if (providers.SelectedItem is not PluginDetails plugin)
                return;
            SelectedPluginId = plugin.Id;
        }
        else
            Decision = (AuthorizationDecision.Allowed, AuthorizationDuration.Once);
        DialogResult = true;
    }

    /// <summary>
    /// 允许在当前调用会话中复用许可。
    /// </summary>
    /// <param name="sender">允许当前会话按钮。</param>
    /// <param name="e">单击事件。</param>
    private void AllowSession(object sender, RoutedEventArgs e)
    {
        Decision = (AuthorizationDecision.Allowed, AuthorizationDuration.Session);
        DialogResult = true;
    }

    /// <summary>
    /// 为当前身份和资源记录长期许可。
    /// </summary>
    /// <param name="sender">长期允许按钮。</param>
    /// <param name="e">单击事件。</param>
    private void AllowAlways(object sender, RoutedEventArgs e)
    {
        Decision = (AuthorizationDecision.Allowed, AuthorizationDuration.Persistent);
        DialogResult = true;
    }

    /// <summary>
    /// 拒绝当前请求并记录长期拒绝。
    /// </summary>
    /// <param name="sender">始终拒绝按钮。</param>
    /// <param name="e">单击事件。</param>
    private void DenyAlways(object sender, RoutedEventArgs e)
    {
        Decision = (AuthorizationDecision.Denied, AuthorizationDuration.Persistent);
        DialogResult = true;
    }

    #endregion
}
