using System.Windows;
using System.Windows.Controls;
using ExtenderApp.Abstract;
using Microsoft.Win32;

namespace ExtenderApp.MainViews.Views;

/// <summary>
/// 仅由当前桌面用户发起的资料选择、校验和恢复确认。
/// </summary>
public partial class BackupPanel : UserControl
{
    /// <summary>
    /// 宿主设置页面注入的资料服务。
    /// </summary>
    internal IBackupService Service { get; set; } = null!;

    /// <summary>
    /// 用户单独选择的下载或媒体原件。
    /// </summary>
    private string[] _originals = [];

    /// <summary>
    /// 原件恢复到的本机目录。
    /// </summary>
    private string? _folder;

    /// <summary>
    /// 当前展示且尚未消费的校验结果。
    /// </summary>
    private RestorePreview? _preview;

    /// <summary>
    /// 当前后台操作的取消入口。
    /// </summary>
    private CancellationTokenSource? _operation;

    /// <summary>
    /// 初始化选择控件，离开设置时取消仍在等待的操作。
    /// </summary>
    public BackupPanel()
    {
        InitializeComponent();
        Unloaded += (_, _) => _operation?.Cancel();
    }

    #region 创建备份

    /// <summary>
    /// 用户选择读取所有可用的插件声明。
    /// </summary>
    /// <param name="sender">读取按钮。</param>
    /// <param name="e">单击事件。</param>
    private async void ListSources(object sender, RoutedEventArgs e)
    {
        choices.Children.Clear();
        await RunAsync(async token =>
        {
            var options = await Task.Run(() => Service.ListAsync(token), token);
            foreach (var option in options)
                choices.Children.Add(new CheckBox
                {
                    Content = $"{option.Title}（{option.Id}）",
                    Tag = option.Id,
                    IsChecked = option.Selected,
                    Margin = new Thickness(0, 3, 0, 3)
                });
            status.Text = "请确认范围，未保存的更改不会进入备份。";
        });
    }

    /// <summary>
    /// 单独选择要写入归档的用户原件。
    /// </summary>
    /// <param name="sender">原件选择按钮。</param>
    /// <param name="e">单击事件。</param>
    private void ChooseFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Multiselect = true, Title = "选择下载或媒体原件" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        _originals = dialog.FileNames;
        originalList.Text = string.Join("\n", _originals);
    }

    /// <summary>
    /// 清空原件选择，不更改任何文件。
    /// </summary>
    /// <param name="sender">清空按钮。</param>
    /// <param name="e">单击事件。</param>
    private void ClearFiles(object sender, RoutedEventArgs e)
    {
        _originals = [];
        originalList.Text = string.Empty;
    }

    /// <summary>
    /// 将用户选择的资料写入新的归档。
    /// </summary>
    /// <param name="sender">创建按钮。</param>
    /// <param name="e">单击事件。</param>
    private async void CreateBackup(object sender, RoutedEventArgs e)
    {
        string[] selected = Selected(choices);
        if (selected.Length == 0 && _originals.Length == 0)
        {
            status.Text = "请先读取并选择备份范围，或单独选择原件。";
            return;
        }
        var dialog = new SaveFileDialog
        {
            FileName = $"ExtenderApp-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            Filter = "ZIP 备份|*.zip", Title = "创建新的备份文件，已有备份不会被覆盖"
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        string path = dialog.FileName;
        int? days = int.TryParse((retention.SelectedItem as ComboBoxItem)?.Tag as string, out var count) ? count : null;
        await RunAsync(async token =>
            status.Text = await Task.Run(() => Service.CreateAsync(path, selected, _originals, days, token), token));
    }

    #endregion

    #region 预览和恢复

    /// <summary>
    /// 更换原件目的目录后要求重新预览。
    /// </summary>
    /// <param name="sender">选择目录按钮。</param>
    /// <param name="e">单击事件。</param>
    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择媒体和下载原件恢复目录" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        _folder = dialog.FolderName;
        folderLabel.Text = _folder;
        ClearPreview();
    }

    /// <summary>
    /// 对文件、目的位置和已有资料冲突逐项预览。
    /// </summary>
    /// <param name="sender">预览按钮。</param>
    /// <param name="e">单击事件。</param>
    private async void ShowPreview(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "ZIP 备份|*.zip" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
            return;
        string path = dialog.FileName;
        ClearPreview();
        await RunAsync(async token =>
        {
            _preview = await Task.Run(() => Service.PreviewAsync(path, _folder, token), token);
            summary.Text = _preview.Summary;
            foreach (var item in _preview.Items)
                previewItems.Children.Add(new CheckBox
                {
                    Content = new TextBlock
                    {
                        Text = $"{item.Name} · {item.Status}\n{item.Target}",
                        TextWrapping = TextWrapping.Wrap
                    },
                    IsEnabled = item.CanRestore,
                    Tag = item.Name,
                    Margin = new Thickness(0, 4, 0, 4)
                });
            restoreButton.IsEnabled = _preview.Items.Any(i => i.CanRestore);
            status.Text = "预览完成，请勾选需要恢复的项目。";
        });
    }

    /// <summary>
    /// 恢复和覆盖分别确认。拒绝覆盖时不执行本次恢复。
    /// </summary>
    /// <param name="sender">恢复按钮。</param>
    /// <param name="e">单击事件。</param>
    private async void RestoreBackup(object sender, RoutedEventArgs e)
    {
        var preview = _preview;
        var names = Selected(previewItems);
        if (preview == null || names.Length == 0)
        {
            status.Text = "请选择要恢复的文件。";
            return;
        }
        var owner = Window.GetWindow(this);
        if (MessageBox.Show(owner, $"确认恢复选中的 {names.Length} 项？请在恢复后重启应用并检查文件位置。",
            "确认恢复", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        var targets = preview.Items.Where(item => item.Overwrite && names.Contains(item.Name)).Select(i => i.Target).ToArray();
        if (targets.Length != 0 && MessageBox.Show(owner, "下列已有文件将被覆盖。同版应用资料和用户原件不会另存副本，确认继续？\n" + string.Join("\n", targets),
            "单独确认覆盖", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        ClearPreview();
        await RunAsync(async token =>
            status.Text = await Task.Run(() => Service.RestoreAsync(preview, names, targets.Length != 0, token), token));
    }

    /// <summary>
    /// 清除已经过期或使用过的预览。
    /// </summary>
    private void ClearPreview()
    {
        _preview = null;
        summary.Text = string.Empty;
        previewItems.Children.Clear();
        restoreButton.IsEnabled = false;
    }

    #endregion

    #region 操作控制

    /// <summary>
    /// 仅收集有效且由用户勾选的条目。
    /// </summary>
    /// <param name="panel">承载选项的控件。</param>
    /// <returns>已选文件或资料标识。</returns>
    private static string[] Selected(StackPanel panel) => panel.Children.OfType<CheckBox>()
        .Where(item => item.IsEnabled && item.IsChecked == true).Select(item => (string)item.Tag).ToArray();

    /// <summary>
    /// 取消当前后台操作，不删除已完成的恢复项。
    /// </summary>
    /// <param name="sender">取消按钮。</param>
    /// <param name="e">单击事件。</param>
    private void CancelOperation(object sender, RoutedEventArgs e) => _operation?.Cancel();

    /// <summary>
    /// 同一设置页面一次只允许一项备份或恢复操作。
    /// </summary>
    /// <param name="work">准备执行的操作。</param>
    /// <returns>状态更新完成的任务。</returns>
    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        using var operation = new CancellationTokenSource();
        _operation = operation;
        operations.IsEnabled = false;
        cancel.Visibility = Visibility.Visible;
        status.Text = "处理中…";
        try
        {
            await work(operation.Token);
        }
        catch (OperationCanceledException)
        {
            status.Text = "操作已取消，已恢复的文件保留。";
        }
        catch (Exception ex)
        {
            status.Text = "操作未完成：" + ex.Message;
        }
        finally
        {
            _operation = null;
            cancel.Visibility = Visibility.Collapsed;
            operations.IsEnabled = true;
        }
    }

    #endregion
}
