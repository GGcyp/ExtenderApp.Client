using System.Windows;
using System.Windows.Threading;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.MainViews.Windows;

/// <summary>
/// 在宿主界面线程显示提供者选择或授权请求，调用取消时关闭弹窗。
/// </summary>
internal sealed class AuthorizationPrompt : IAuthorizationPrompt
{
    /// <summary>
    /// 提供宿主当前主窗口。
    /// </summary>
    private readonly IMainWindowService _windows;

    /// <summary>
    /// 创建宿主授权交互服务。
    /// </summary>
    /// <param name="windows">主窗口服务。</param>
    public AuthorizationPrompt(IMainWindowService windows)
    {
        _windows = windows;
    }

    #region 用户决策

    /// <summary>
    /// 在宿主界面告知用户长期决定未保存，本次操作已阻止。
    /// </summary>
    /// <param name="message">资料服务返回的失败原因。</param>
    /// <returns>用户关闭提示的任务。</returns>
    public async Task ReportSaveFailureAsync(string message)
    {
        if (Application.Current is { } app && !app.Dispatcher.HasShutdownStarted)
            await app.Dispatcher.InvokeAsync(() => MessageBox.Show($"未保存长期决定，本次操作已阻止。\n{message}",
                "授权保存失败", MessageBoxButton.OK, MessageBoxImage.Warning));
    }

    /// <summary>
    /// 让用户为本次请求指定一个候选插件。
    /// </summary>
    /// <param name="capabilityId">待执行的操作标识。</param>
    /// <param name="candidates">符合条件的候选插件详情。</param>
    /// <param name="cancellationToken">本次选择的取消令牌。</param>
    /// <returns>选定的插件标识，无法显示选择窗口时返回空引用。</returns>
    /// <exception cref="OperationCanceledException">请求被取消，或用户取消选择、关闭窗口。</exception>
    public async Task<string?> ChooseProviderAsync(string capabilityId, IReadOnlyList<PluginDetails> candidates, CancellationToken cancellationToken)
    {
        var dialog = await ShowAsync(() => new AuthorizationWindow(capabilityId, candidates), cancellationToken);
        if (dialog == null)
            return null;
        return dialog.SelectedPluginId ?? throw new OperationCanceledException("用户取消了插件选择。");
    }

    /// <summary>
    /// 等待用户明确选择授权期限，无法显示窗口或用户关闭时拒绝。
    /// </summary>
    /// <param name="request">需要确认的授权请求。</param>
    /// <param name="cancellationToken">本次调用的取消令牌。</param>
    /// <returns>用户对本次请求作出的决定。</returns>
    public async Task<(AuthorizationDecision Decision, AuthorizationDuration Duration)> ConfirmAsync(
        AuthorizationRequest request, CancellationToken cancellationToken)
    {
        var dialog = await ShowAsync(() => new AuthorizationWindow(request), cancellationToken);
        return dialog?.Decision ?? (AuthorizationDecision.Denied, AuthorizationDuration.Once);
    }

    #endregion

    #region 窗口调度

    /// <summary>
    /// 在宿主主窗口上显示对话框并等待用户结束交互。
    /// </summary>
    /// <param name="createDialog">在界面线程创建对话框的入口。</param>
    /// <param name="cancellationToken">终止交互的取消令牌。</param>
    /// <returns>已结束交互的对话框，无法显示时返回空引用。</returns>
    private async Task<AuthorizationWindow?> ShowAsync(Func<AuthorizationWindow> createDialog, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Application.Current is not { } app || app.Dispatcher.HasShutdownStarted)
            return null;

        return await app.Dispatcher.InvokeAsync(() =>
        {
            if (_windows.CurrentMainWindow is not Window { IsVisible: true, IsEnabled: true } owner)
                return null;

            var dialog = createDialog();
            dialog.Owner = owner;
            using var registration = cancellationToken.Register(() => app.Dispatcher.InvokeAsync(() =>
            {
                if (dialog.IsVisible)
                    dialog.Close();
            }));
            cancellationToken.ThrowIfCancellationRequested();
            dialog.ShowDialog();
            cancellationToken.ThrowIfCancellationRequested();
            return dialog;
        }, DispatcherPriority.Normal, cancellationToken);
    }

    #endregion
}
