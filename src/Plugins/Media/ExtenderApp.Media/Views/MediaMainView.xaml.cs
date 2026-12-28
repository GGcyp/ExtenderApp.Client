using System.Windows;
using ExtenderApp.Media.ViewModels;
using ExtenderApp.Views;

namespace ExtenderApp.Media.Views;

/// <summary>
/// 将本机拖入的文件交给同一播放列表。
/// </summary>
public partial class MediaMainView : ExtenderAppView
{
    /// <summary>
    /// 初始化页面和本机文件拖放。
    /// </summary>
    public MediaMainView()
    {
        InitializeComponent();
        AllowDrop = true;
        DragEnter += OnFilesEntered;
        Drop += OnFilesDropped;
    }

    /// <summary>
    /// 仅接受系统文件列表。
    /// </summary>
    /// <param name="sender">拖放页面。</param>
    /// <param name="e">拖入事件。</param>
    private void OnFilesEntered(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>
    /// 将文件逐项交由播放模型检查。
    /// </summary>
    /// <param name="sender">拖放页面。</param>
    /// <param name="e">释放拖放的事件。</param>
    private void OnFilesDropped(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            GetViewModel<MediaMainViewModel>()?.AddMediaInfo(paths);
        e.Handled = true;
    }
}
