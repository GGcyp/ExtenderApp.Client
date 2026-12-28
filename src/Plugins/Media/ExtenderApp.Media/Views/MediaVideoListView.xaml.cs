using System.Windows;
using System.Windows.Controls;
using System.IO;
using ExtenderApp.History.Contracts;
using ExtenderApp.Media.ViewModels;
using ExtenderApp.Views;
using Microsoft.Win32;

namespace ExtenderApp.Media.Views
{
    /// <summary>
    /// MediaVideoListView.xaml 的交互逻辑
    /// </summary>
    public partial class MediaVideoListView : ExtenderAppView
    {
        public MediaVideoListView()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 将所选文件加入当前活动页面的播放列表。
        /// </summary>
        /// <param name="sender">发起选片的按钮。</param>
        /// <param name="e">按钮点击事件。</param>
        private void AddLocalVideo_Click(object sender, RoutedEventArgs e)
        {
            // 添加本地视频的逻辑
            var openFileDialog = new OpenFileDialog
            {
                Title = "打开视频文件",
                Filter = "视频文件|*.mp4;*.avi;*.mkv;*.mov;*.wmv|所有文件|*.*",
                AddToRecent = false,
                Multiselect = true
            };

            if (openFileDialog.ShowDialog() == true)
            {
                GetViewModel<MediaMainViewModel>()?.AddMediaInfo(openFileDialog.FileNames);
            }
        }

        /// <summary>
        /// 列出观看历史，允许用户按原位置打开或重新选择同一文件。
        /// </summary>
        /// <param name="sender">观看记录按钮。</param>
        /// <param name="e">点击事件。</param>
        private async void ShowHistory(object sender, RoutedEventArgs e)
        {
            if (GetViewModel<MediaMainViewModel>() is not { } model)
                return;
            var history = await model.Playback.QueryAsync(HistoryCategory.Watch, null, null, 100);
            if (!IsLoaded || !history.IsSuccess)
                return;
            var menu = new ContextMenu { PlacementTarget = (Button)sender };
            foreach (var entry in history.Value!)
            {
                var row = new MenuItem { Header = entry.DisplayName, ToolTip = entry.FilePath };
                var open = new MenuItem { Header = "打开" };
                open.Click += (_, _) =>
                {
                    model.AddMediaInfo([entry.FilePath!]);
                    if (model.MediaInfos.FirstOrDefault(m => m.MediaUri == new Uri(entry.FilePath!)) is { } media)
                        model.OpenMediaInfoCommand.Execute(media);
                };
                var locate = new MenuItem { Header = "重新定位", Tag = entry };
                locate.Click += LocateMedia;
                row.Items.Add(open);
                row.Items.Add(locate);
                menu.Items.Add(row);
            }
            if (menu.Items.Count == 0)
                menu.Items.Add(new MenuItem { Header = "尚无观看记录", IsEnabled = false });
            menu.IsOpen = true;
        }

        /// <summary>
        /// 只在用户选择并确认后修改观看记录的路径。
        /// </summary>
        /// <param name="sender">携带原记录的菜单项。</param>
        /// <param name="e">点击事件。</param>
        private async void LocateMedia(object sender, RoutedEventArgs e)
        {
            if (GetViewModel<MediaMainViewModel>() is not { } model || ((MenuItem)sender).Tag is not HistoryEntry entry)
                return;
            var picker = new OpenFileDialog { Title = "定位原媒体文件", FileName = entry.DisplayName, AddToRecent = false };
            if (picker.ShowDialog() != true || MessageBox.Show($"将记录中的 {entry.FilePath} 改为 {picker.FileName}？",
                "重新定位", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            try
            {
                var result = await model.Playback.RelocateAsync(entry, new FileInfo(picker.FileName));
                if (result.IsSuccess)
                    model.AddMediaInfo([picker.FileName]);
                else
                    MessageBox.Show(result.Message, "未能重新定位");
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "未能重新定位");
            }
        }
    }
}
