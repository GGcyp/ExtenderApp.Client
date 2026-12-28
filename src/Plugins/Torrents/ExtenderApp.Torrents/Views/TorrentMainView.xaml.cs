using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ExtenderApp.Contracts;
using ExtenderApp.Torrents.Contracts;
using ExtenderApp.Torrents.ViewModels;
using ExtenderApp.Views;
using Microsoft.Win32;
using MonoTorrent;

namespace ExtenderApp.Torrents.Views;

/// <summary>
/// 分离种子预览与正式受理，页面仅在可见期间刷新任务。
/// </summary>
public partial class TorrentMainView : ExtenderAppView
{
    /// <summary>
    /// 页面专用状态刷新计时器。
    /// </summary>
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>
    /// 更新快照期间避免重复读取种子。
    /// </summary>
    private bool _refreshing;

    private TorrentMainViewModel PageModel => (TorrentMainViewModel)DataContext;
    private TorrentModel Model => PageModel.Model;

    /// <summary>
    /// 初始化下载页面。
    /// </summary>
    public TorrentMainView()
    {
        InitializeComponent();
        _timer.Tick += RefreshTasks;
    }

    #region 任务列表

    /// <summary>
    /// 返回页面时恢复任务选择，不自动恢复下载。
    /// </summary>
    /// <param name="sender">下载页面。</param>
    /// <param name="e">加载事件。</param>
    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        var settings = Model.Settings;
        Destination.Text = settings.DefaultDownloadDirectory ?? "";
        KeepFolder.IsChecked = settings.DefaultDownloadDirectory != null;
        DownloadLimit.Text = settings.MaximumDownloadRate.ToString();
        UploadLimit.Text = settings.MaximumUploadRate.ToString();
        SeedingMode.SelectedIndex = (int)settings.SeedingMode;
        SeedMinutes.Text = settings.SeedingTimeLimitMinutes?.ToString() ?? "";
        SeedRatio.Text = settings.SeedingRatioLimit?.ToString() ?? "";
        UseTrackers.IsChecked = settings.ExtraTrackersEnabled;
        Trackers.Text = string.Join(Environment.NewLine, settings.ExtraTrackers);
        _timer.Start();
        RefreshTasks(sender, e);
    }

    /// <summary>
    /// 离开页面时停止刷新。
    /// </summary>
    /// <param name="sender">下载页面。</param>
    /// <param name="e">卸载事件。</param>
    private void OnPageUnloaded(object sender, RoutedEventArgs e) => _timer.Stop();

    /// <summary>
    /// 展示引擎的当前快照，保留选定的文件。
    /// </summary>
    /// <param name="sender">计时器或下载页面。</param>
    /// <param name="e">刷新事件。</param>
    private async void RefreshTasks(object? sender, EventArgs e)
    {
        if (_refreshing || !IsLoaded)
            return;
        _refreshing = true;
        try
        {
            var previous = (Jobs.SelectedItem as TorrentTaskInfo)?.TaskId.TaskId;
            var tasks = await Model.GetTasksAsync();
            if (!IsLoaded || !tasks.IsSuccess)
                return;
            Jobs.ItemsSource = tasks.Value;
            Jobs.SelectedItem = tasks.Value!.FirstOrDefault(t => t.TaskId.TaskId == Model.SelectedTask);
            if (previous != Model.SelectedTask)
                await ShowFilesAsync();
            if (Model.SaveError is { } error)
                Notice.Text = error;
        }
        catch (Exception error)
        {
            Notice.Text = error.Message;
        }
        finally
        {
            _refreshing = false;
        }
    }

    /// <summary>
    /// 由用户选择任务时更新文件明细。
    /// </summary>
    /// <param name="sender">任务列表。</param>
    /// <param name="e">选择改变事件。</param>
    private async void OnJobSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || Jobs.SelectedItem is not TorrentTaskInfo selected)
            return;
        Model.SelectedTask = selected.TaskId.TaskId;
        try
        {
            await ShowFilesAsync();
        }
        catch (Exception error)
        {
            Notice.Text = error.Message;
        }
    }

    /// <summary>
    /// 按当前任务读取种子文件，迟到结果不改变新选择。
    /// </summary>
    /// <returns>加载文件明细的任务。</returns>
    private async Task ShowFilesAsync()
    {
        TaskFiles.ItemsSource = null;
        if (Jobs.SelectedItem is not TorrentTaskInfo selected)
            return;
        var metadata = await Model.GetFilesAsync(selected.TaskId.TaskId);
        if (IsLoaded && Model.SelectedTask == selected.TaskId.TaskId)
        {
            TaskFiles.ItemsSource = metadata.Files;
            Notice.Text = selected.Message ?? metadata.Name;
        }
    }

    /// <summary>
    /// 将当前选择提交给任务模型，移除时保留用户文件。
    /// </summary>
    /// <param name="sender">操作按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (Jobs.SelectedItem is not TorrentTaskInfo task)
            return;
        var id = task.TaskId;
        try
        {
            Result result;
            switch (((Button)sender).Tag)
            {
                case "Pause": result = await Model.PauseAsync(id); break;
                case "Resume": result = await Model.ResumeAsync(id); break;
                case "Seed": result = await Model.StartSeedingAsync(id); break;
                case "Stop": result = await Model.StopSeedingAsync(id); break;
                case "Cancel": result = await Model.CancelAsync(id); break;
                case "Remove":
                    if (MessageBox.Show("是否移除任务并保留下载文件？", "移除任务", MessageBoxButton.YesNo,
                        MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return;
                    result = await Model.RemoveAsync(id);
                    if (result.IsSuccess)
                        TaskFiles.ItemsSource = null;
                    break;
                case "Metadata":
                    var seed = new OpenFileDialog { Title = "提供与原任务一致的种子", Filter = "BT 种子|*.torrent", AddToRecent = false };
                    if (seed.ShowDialog() != true)
                        return;
                    result = await Model.RestoreMetadataAsync(id.TaskId, seed.FileName);
                    if (result.IsSuccess && IsLoaded)
                        await ShowFilesAsync();
                    break;
                case "Relocate":
                    var picker = new OpenFolderDialog { Title = "选择已有下载文件所在的根目录", AddToRecent = false };
                    if (picker.ShowDialog() != true || MessageBox.Show(
                        $"将“{task.Title}”的保存位置重新定位到 {picker.FolderName}？校验通过后采用新路径，保留原文件，不自动下载。",
                        "重新定位", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                        return;
                    result = await Model.RelocateAsync(id.TaskId, picker.FolderName);
                    break;
                case "Folder":
                    var path = await Model.GetDirectoryAsync(id.TaskId);
                    if (!Directory.Exists(path))
                        throw new DirectoryNotFoundException("保存目录不可用。");
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    return;
                case "Play" when TaskFiles.SelectedItem is TorrentFileInfo file:
                    result = await Model.OpenVideoAsync(id.TaskId, file.FileIndex);
                    break;
                case "Priority" when TaskFiles.SelectedItem is TorrentFileInfo choice:
                    result = await Model.SetFilePriorityAsync(id, choice.FileIndex,
                        Priority.SelectedIndex == 4 ? null : (TorrentFilePriority)Priority.SelectedIndex);
                    break;
                default: Notice.Text = "请先选择文件。"; return;
            }
            Notice.Text = result.IsSuccess ? "操作已完成。" : result.Message;
        }
        catch (Exception error)
        {
            Notice.Text = error.Message;
        }
    }

    #endregion

    /// <summary>
    /// 验证编辑草稿后一次性提交，拒绝负数、无效限额和未知 Tracker 协议。
    /// </summary>
    /// <param name="sender">保存按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        try
        {
            var settings = Model.Settings with
            {
                MaximumDownloadRate = int.Parse(DownloadLimit.Text),
                MaximumUploadRate = int.Parse(UploadLimit.Text),
                DefaultDownloadDirectory = KeepFolder.IsChecked == true ? Destination.Text : null,
                SeedingMode = (TorrentSeedingMode)SeedingMode.SelectedIndex,
                SeedingTimeLimitMinutes = string.IsNullOrWhiteSpace(SeedMinutes.Text) ? null : int.Parse(SeedMinutes.Text),
                SeedingRatioLimit = string.IsNullOrWhiteSpace(SeedRatio.Text) ? null : double.Parse(SeedRatio.Text),
                ExtraTrackersEnabled = UseTrackers.IsChecked == true,
                ExtraTrackers = Trackers.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Distinct(StringComparer.Ordinal).ToList()
            };
            var result = await Model.SaveSettingsAsync(settings);
            Notice.Text = result.IsSuccess ? "已保存下载设置。" : result.Message;
        }
        catch (Exception error)
        {
            Notice.Text = $"请检查参数，下载设置未完成提交。{error.Message}";
        }
    }

    #region 添加下载

    /// <summary>
    /// 提交跨插件的本地预览，已有草稿必须经用户确认后才替换。
    /// </summary>
    /// <param name="source">获准访问的完整种子路径。</param>
    /// <param name="metadata">已解析的文件清单。</param>
    /// <returns>页面能否接收本次预览。</returns>
    internal Result ShowPreview(string source, TorrentMetadata metadata)
    {
        if (PageModel.Preview != null)
            return Result.Failure("已有预览正在读取，请稍后再试。", errorCode: "torrents.preview_busy");
        if (!string.IsNullOrWhiteSpace(SourcePath.Text) &&
            MessageBox.Show("用新种子替换当前添加页面的选择？", "切换种子", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return Result.Failure("已保留当前选择。", errorCode: ErrorCodes.PermissionDenied);
        Sections.SelectedItem = AddPage;
        SourcePath.Text = source;
        PageModel.Metadata = metadata;
        PageModel.MagnetBytes = null;
        Choices.ItemsSource = metadata.Files;
        Notice.Text = metadata.Name;
        return Result.Success();
    }

    /// <summary>
    /// 选择本机标准种子文件。
    /// </summary>
    /// <param name="sender">选择按钮。</param>
    /// <param name="e">点击事件。</param>
    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = "BT 种子|*.torrent", AddToRecent = false };
        if (picker.ShowDialog() == true)
            SourcePath.Text = picker.FileName;
    }

    /// <summary>
    /// 切换来源时撤销旧的预览。
    /// </summary>
    /// <param name="sender">来源输入框。</param>
    /// <param name="e">内容变化事件。</param>
    private void OnSourceChanged(object sender, TextChangedEventArgs e)
    {
        if (DataContext is not TorrentMainViewModel page)
            return;
        page.Preview?.Cancel();
        page.Metadata = null;
        page.MagnetBytes = null;
        Choices.ItemsSource = null;
    }

    /// <summary>
    /// 取消本次磁力或文件元数据请求。
    /// </summary>
    /// <param name="sender">取消按钮。</param>
    /// <param name="e">点击事件。</param>
    private void OnCancelPreview(object sender, RoutedEventArgs e) => PageModel.Preview?.Cancel();

    /// <summary>
    /// 确认联网后获取磁力元数据，或离线解析本地种子。
    /// </summary>
    /// <param name="sender">预览按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void OnPreview(object sender, RoutedEventArgs e)
    {
        var page = PageModel;
        if (page.Preview != null)
            return;
        using var pending = new CancellationTokenSource();
        page.Preview = pending;
        string source = SourcePath.Text.Trim();
        try
        {
            TorrentMetadata metadata;
            byte[]? bytes = null;
            if (source.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                if (MessageBox.Show("是否联网获取磁力链接的文件列表？", "获取元数据", MessageBoxButton.YesNo,
                    MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                bytes = await Model.PreviewMagnetAsync(source, pending.Token);
                metadata = TorrentModel.Describe(await Torrent.LoadAsync(bytes.AsMemory()));
            }
            else
            {
                var result = await Model.GetMetadataAsync(source, pending.Token);
                if (!result.IsSuccess)
                    throw new InvalidDataException(result.Message);
                metadata = result.Value!;
            }
            pending.Token.ThrowIfCancellationRequested();
            page.Metadata = metadata;
            page.MagnetBytes = bytes;
            Choices.ItemsSource = metadata.Files;
            Notice.Text = metadata.Name;
        }
        catch (OperationCanceledException)
        {
            Notice.Text = "已取消预览。";
        }
        catch (Exception error)
        {
            Notice.Text = error.Message;
        }
        finally
        {
            page.Preview = null;
        }
    }

    /// <summary>
    /// 由用户选择本次任务的保存位置。
    /// </summary>
    /// <param name="sender">目录按钮。</param>
    /// <param name="e">点击事件。</param>
    private void OnPickDestination(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { AddToRecent = false };
        if (picker.ShowDialog() == true)
            Destination.Text = picker.FolderName;
    }

    /// <summary>
    /// 根据用户选择一次性提交完整任务标识与任务参数。
    /// </summary>
    /// <param name="sender">提交按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (PageModel.Metadata is not { } metadata || Choices.SelectedItems.Count == 0 || !Directory.Exists(Destination.Text))
        {
            Notice.Text = "请确认文件选择和保存目录。";
            return;
        }
        var button = (Button)sender;
        button.IsEnabled = false;
        try
        {
            var selected = Choices.SelectedItems.Cast<TorrentFileInfo>().ToDictionary(f => f.FileIndex, _ => TorrentFilePriority.Normal);
            var settings = Model.Settings;
            var request = new AddTorrentRequest(new(Model.PluginId, Guid.NewGuid()), SourcePath.Text.Trim(),
                metadata.InfoHash, Destination.Text, selected, settings.SeedingMode,
                settings.SeedingTimeLimitMinutes, settings.SeedingRatioLimit);
            var result = PageModel.MagnetBytes is { } bytes
                ? await Model.AcceptAsync(request, bytes, CancellationToken.None)
                : await Model.AddAsync(request);
            Notice.Text = result.IsSuccess ? "任务已受理，可在任务页查看状态。" : result.Message;
        }
        catch (Exception error)
        {
            Notice.Text = error.Message;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    #endregion
}
