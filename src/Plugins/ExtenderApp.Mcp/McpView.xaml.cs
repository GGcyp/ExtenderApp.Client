using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ExtenderApp.Views;

namespace ExtenderApp.Mcp;

/// <summary>
/// 由用户核对操作系统进程身份并控制本机监听。
/// </summary>
internal partial class McpView : ExtenderAppView
{
    /// <summary>
    /// 跨页面维持绑定的本次插件运行服务。
    /// </summary>
    private readonly McpServer _server;

    /// <summary>
    /// 显示当前监听状态，页面创建不会发起连接。
    /// </summary>
    /// <param name="server">本机监听服务。</param>
    public McpView(McpServer server)
    {
        InitializeComponent();
        _server = server;
        Status.SetBinding(TextBlock.TextProperty, new Binding(nameof(McpServer.Status)) { Source = server });
        Endpoint.SetBinding(TextBox.TextProperty, new Binding(nameof(McpServer.Endpoint))
            { Source = server, Mode = BindingMode.OneWay });
    }

    /// <summary>
    /// 使用本机进程句柄确定用户要授权的具体实例，忽略 MCP 客户端自报名称。
    /// </summary>
    /// <param name="sender">绑定按钮。</param>
    /// <param name="e">单击事件。</param>
    private void BindClient(object sender, RoutedEventArgs e)
    {
        Process? process = null;
        try
        {
            if (!int.TryParse(ProcessId.Text, out int id) || id <= 0 || id == Environment.ProcessId)
                throw new ArgumentException("请输入外部客户端正在使用的进程 ID。");
            process = Process.GetProcessById(id);
            if (process.SafeHandle.IsInvalid || process.HasExited ||
                process.MainModule?.FileName is not { Length: > 0 } path)
                throw new InvalidOperationException("无法核实客户端进程。");
            var prompt = $"客户端程序：{path}\n进程 ID：{id}\n启动时间：{process.StartTime:G}\n\n是否仅允许该进程连接并请求 media.status？";
            if (MessageBox.Show(Window.GetWindow(this), prompt, "确认本机 MCP 客户端", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            _server.Bind(process);
            process = null;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "无法绑定客户端", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>
    /// 等待连接关闭并结束当前调用会话。
    /// </summary>
    /// <param name="sender">解除绑定按钮。</param>
    /// <param name="e">单击事件。</param>
    private async void UnbindClient(object sender, RoutedEventArgs e) => await _server.UnbindAsync();
}
