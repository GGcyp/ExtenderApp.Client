using System.Windows.Controls;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.ViewModels;

namespace ExtenderApp.MainViews.ViewModels
{
    /// <summary>
    /// 提供设置导航和当前窗口按需查看的旧版资料统计。
    /// </summary>
    public class SettingsViewModel : ExtenderAppViewModel
    {
        public IView? CurrentPluginSettingsView { get; set; }

        public RelayCommand<TextBlock> ScrollToTopCommand { get; set; }

        /// <summary>
        /// 初始化设置命令，打开窗口时不访问旧版目录。
        /// </summary>
        public SettingsViewModel()
        {
            ScrollToTopCommand = new(ScrollToTop);
            InspectLegacyCommand = new(InspectLegacyAsync);
        }

        #region 旧版资料

        /// <summary>
        /// 由用户发起的盘点命令，同一窗口不重复发起进行中的检查。
        /// </summary>
        public AsyncRelayCommand InspectLegacyCommand { get; }

        /// <summary>
        /// 当前设置窗口显示的盘点进度或结果。
        /// </summary>
        public string LegacyReport { get; private set; } = string.Empty;

        /// <summary>
        /// 页面离开或更换模型后取消本次盘点，清除当前显示内容。
        /// </summary>
        internal void CancelLegacyInspection()
        {
            InspectLegacyCommand.Cancel();
            LegacyReport = string.Empty;
        }

        /// <summary>
        /// 在后台分别检查两个历史目录，仅向仍在使用本次请求的页面交付结果。
        /// </summary>
        /// <param name="token">当前盘点命令的取消令牌。</param>
        /// <returns>两个目录的盘点及结果交付任务。</returns>
        private async Task InspectLegacyAsync(CancellationToken token)
        {
            LegacyReport = "正在检查旧版目录…";
            try
            {
                var report = await Task.Run(() =>
                {
                    string data = InspectDirectory(ProgramDirectory.DataPath, token);
                    string torrents = InspectDirectory(Path.Combine(ProgramDirectory.AppRootPath, "TorrentSave"), token);
                    return $"{data}\n\n{torrents}";
                }, token);
                if (!token.IsCancellationRequested && !IsDisposed)
                    LegacyReport = report;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // 页面已离开，不再更新显示内容。
            }
        }

        /// <summary>
        /// 只读取文件系统元数据，统计可访问文件长度并单独说明跳过的入口。
        /// </summary>
        /// <param name="path">部署目录下的旧版资料来源。</param>
        /// <param name="token">本次盘点的取消令牌。</param>
        /// <returns>来源路径、逻辑大小及未统计情况。</returns>
        private static string InspectDirectory(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var root = new DirectoryInfo(path);
            var pending = new Stack<DirectoryInfo>();
            pending.Push(root);
            decimal bytes = 0;
            long skipped = 0, unreadable = 0;
            while (pending.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested();
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(directory.FullName);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    if (ReferenceEquals(directory, root))
                    {
                        return error is FileNotFoundException or DirectoryNotFoundException
                            ? $"{path}\n未找到旧版目录。"
                            : $"{path}\n无法访问目录，未统计。";
                    }
                    unreadable++;
                    continue;
                }
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (ReferenceEquals(directory, root))
                        return $"{path}\n目录是重解析点，已跳过，未统计。";
                    skipped++;
                    continue;
                }
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    if (ReferenceEquals(directory, root))
                        return $"{path}\n同名项目不是目录，未统计。";
                    unreadable++;
                    continue;
                }
                try
                {
                    foreach (var entry in directory.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                            skipped++;
                        else if (entry is DirectoryInfo child)
                            pending.Push(child);
                        else if (entry is FileInfo file)
                            bytes += file.Length;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    unreadable++;
                }
            }

            string result = $"{path}\n已统计逻辑大小 {bytes:N0} 字节。";
            if (skipped != 0 || unreadable != 0)
                result += $"\n未统计 {skipped:N0} 个重解析点、{unreadable:N0} 个无法完整读取的项目，子目录中的遗漏数量未知。";
            return result;
        }

        #endregion

        #region 设置导航

        public void SetMainViewSettings(IMainViewSettings mainViewSettings)
        {
            //IList list = View.navigationBar.Children;

            //list.Add(mainViewSettings.CreateSettingsNavigationButton(View.basicSettings));
            //list.Add(mainViewSettings.CreateSettingsNavigationButton(View.pluginSettings));
        }

        public void InitMainViewSettings()
        {
            //var collection = View.navigationBar.Children;
            //for (int i = 0; i < collection.Count; i++)
            //{
            //    if (collection[i] is Button button)
            //    {
            //        button.Command = ScrollToTopCommand;
            //    }
            //}
        }

        public void ScrollToTop(TextBlock block)
        {
            if (block == null)
                return;

            // 获取 ScrollViewer 内容面板（StackPanel）
            //var panel = View.settingsPanel; // 不是 Block.Parent，也不是 Block.Parent.Parent

            //var scrollViewer = View.settingsBar;
            //if (panel == null || scrollViewer == null)
            //    return;

            //panel.UpdateLayout();
            //scrollViewer.UpdateLayout();

            //// 计算 Block 相对于内容面板的 Y 坐标
            //var transform = Block.TransformToAncestor(panel);
            //var point = transform.Transform(new Point(0, 0));

            //// 滚动到该控件的顶部
            //scrollViewer.ScrollToVerticalOffset(point.Y);
        }

        #endregion
    }
}
