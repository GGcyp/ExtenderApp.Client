using System.Windows;
using System.Windows.Controls;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Views;

namespace ExtenderApp.Nodes;

/// <summary>
/// 仅请求用户指定的节点和任务，页面关闭时只取消本地等待。
/// </summary>
internal partial class NodesView : ExtenderAppView, IDisposable
{
    /// <summary>
    /// 业务操作入口。
    /// </summary>
    private readonly INodeService _service;

    /// <summary>
    /// 页面当前生命周期。
    /// </summary>
    private readonly CancellationTokenSource _leaving = new();

    /// <summary>
    /// 展示本机登记，不主动建立连接。
    /// </summary>
    /// <param name="service">节点插件服务。</param>
    public NodesView(INodeService service)
    {
        InitializeComponent();
        _service = service;
        Nodes.ItemsSource = service.Addresses;
    }

    /// <summary>
    /// 编辑目标时清除旧目标的任务和查询结果。
    /// </summary>
    /// <param name="sender">节点或提供者输入框。</param>
    /// <param name="e">文本变化事件。</param>
    private void ChangeTarget(object sender, TextChangedEventArgs e)
    {
        TaskId?.Clear();
        if (Status != null)
            Status.Text = "";
    }

    /// <summary>
    /// 更换节点后清除旧任务，避免误发到其他网关。
    /// </summary>
    /// <param name="sender">节点列表。</param>
    /// <param name="e">选择事件。</param>
    private void SelectNode(object sender, SelectionChangedEventArgs e)
    {
        if (Nodes.SelectedItem is not KeyValuePair<Guid, string> node)
            return;
        Identity.Text = node.Key.ToString("D");
        Address.Text = node.Value;
        Provider.Clear();
        TaskId.Clear();
        Status.Text = "";
    }

    /// <summary>
    /// 按用户选择更新管理记录或在目标作用域执行单次操作。
    /// </summary>
    /// <param name="sender">操作按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void Execute(object sender, RoutedEventArgs e)
    {
        var action = (string)((Button)sender).Tag;
        if (!Guid.TryParse(Identity.Text, out var node) || node == Guid.Empty)
        {
            Status.Text = "请输入网关生成的节点 UUID。";
            return;
        }

        var token = _leaving.Token;
        Editor.IsEnabled = Nodes.IsEnabled = false;
        try
        {
            if (action is "save" or "remove")
            {
                if (action == "remove" && MessageBox.Show($"移除本机节点 {node} 的管理入口？远端任务和信任关系不变。",
                    "移除节点", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                var result = await _service.UpdateAsync(node, action == "save" ? Address.Text.Trim() : null, token);
                token.ThrowIfCancellationRequested();
                Nodes.ItemsSource = _service.Addresses;
                Status.Text = result.IsSuccess ? "已更新本机管理记录。" : result.Message;
                return;
            }

            var provider = Provider.Text.Trim();
            if (!PluginInfo.IsValidId(provider) || !_service.Addresses.ContainsKey(node))
            {
                Status.Text = "请指定已登记的节点和原提供者标识。";
                return;
            }
            if (action == "connection")
            {
                Status.Text = _service.IsConnected(node, provider)
                    ? "当前提供者连接可用。" : "没有已认证的连接，远端运行状态未知。";
                return;
            }
            if (!Guid.TryParse(TaskId.Text, out var id) || id == Guid.Empty)
            {
                Status.Text = "请输入原任务 UUID。";
                return;
            }
            var task = new PluginTaskId(provider, id);
            if (action == "query")
            {
                var result = await _service.QueryAsync(node, task, token);
                token.ThrowIfCancellationRequested();
                Status.Text = result.IsSuccess && result.Value is { } info
                    ? $"{info.Title}   {info.Status}   {info.Progress:P1}" : result.Message;
            }
            else if (action == "cancel" && MessageBox.Show($"向 {node} 提交取消请求？\n{provider}\n{id}",
                "取消远端任务", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            {
                var result = await _service.CancelAsync(node, task, token);
                token.ThrowIfCancellationRequested();
                Status.Text = result.IsSuccess ? "已收到取消请求的成功响应，请查询最终状态。" :
                    $"{result.Message} 请在原节点核对任务状态。";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 离页只取消本地等待。
        }
        catch (Exception error)
        {
            Status.Text = $"操作未完成（{error.GetType().Name}），未自动重发，请核对原目标。";
        }
        finally
        {
            Editor.IsEnabled = Nodes.IsEnabled = true;
        }
    }

    /// <summary>
    /// 终止当前页面的等待，不提交额外的业务请求。
    /// </summary>
    public void Dispose()
    {
        _leaving.Cancel();
        _leaving.Dispose();
    }
}
