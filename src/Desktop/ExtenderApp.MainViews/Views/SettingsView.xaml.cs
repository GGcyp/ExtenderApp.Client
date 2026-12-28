using ExtenderApp.History.Contracts;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ExtenderApp.Abstract;
using ExtenderApp.MainViews.ViewModels;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Views;

namespace ExtenderApp.MainViews.Views
{
    /// <summary>
    /// 显示宿主设置并管理当前会话的授权及历史隐私。
    /// </summary>
    public partial class SettingsView : ExtenderAppView
    {
        /// <summary>
        /// 提供宿主维护的当前会话授权。
        /// </summary>
        private readonly IAuthorizationService _authorization;

        /// <summary>
        /// 统一读取和提交插件隐私设置的宿主入口。
        /// </summary>
        private readonly IHistoryPrivacyService _privacy;

        /// <summary>
        /// 设置导航的选中背景。
        /// </summary>
        private readonly SolidColorBrush settingsNavigationLightBrushes;

        /// <summary>
        /// 在设置视图可见期间监听授权变化。
        /// </summary>
        /// <param name="authorization">宿主授权服务。</param>
        /// <param name="privacy">宿主隐私管理服务。</param>
        /// <param name="backup">宿主专用备份服务。</param>
        public SettingsView(IAuthorizationService authorization, IHistoryPrivacyService privacy, IBackupService backup)
        {
            _authorization = authorization;
            _privacy = privacy;
            settingsNavigationLightBrushes = new SolidColorBrush(Color.FromRgb(220, 225, 230));
            InitializeComponent();
            backupPanel.Service = backup;
            privateMode.IsChecked = privacy.IsPrivateMode;
            Loaded += (_, _) =>
            {
                _authorization.GrantsChanged += RefreshGrants;
                RefreshGrants();
            };
            Unloaded += (_, _) =>
            {
                _authorization.GrantsChanged -= RefreshGrants;
                (DataContext as SettingsViewModel)?.CancelLegacyInspection();
            };
            DataContextChanged += (_, e) => (e.OldValue as SettingsViewModel)?.CancelLegacyInspection();
        }

        /// <summary>
        /// 在界面线程按调用方展示最新的会话授权。
        /// </summary>
        private void RefreshGrants()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.InvokeAsync(RefreshGrants);
                return;
            }

            if (IsLoaded)
                grants.ItemsSource = _authorization.GetGrants().OrderBy(item => item.CallerType)
                    .ThenBy(item => item.CallerId).ThenBy(item => item.SessionId).ToArray();
        }

        /// <summary>
        /// 撤销选定调用方对目标资源的许可。
        /// </summary>
        /// <param name="sender">当前授权项的撤销按钮。</param>
        /// <param name="e">单击事件。</param>
        private async void RevokeGrant(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: AuthorizationRequest grant })
            {
                var result = await _authorization.RevokeAsync(grant);
                if (!result.IsSuccess)
                    MessageBox.Show($"撤销未保存，原决定仍然有效。\n{result.Message}", "撤销失败",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        #region 隐私管理

        /// <summary>
        /// 立即更新进程内的临时无痕状态，不改变各插件保存策略。
        /// </summary>
        /// <param name="sender">无痕开关。</param>
        /// <param name="e">单击事件。</param>
        private void ChangePrivateMode(object sender, RoutedEventArgs e)
        {
            try
            {
                _privacy.IsPrivateMode = privateMode.IsChecked == true;
            }
            catch (UnauthorizedAccessException ex)
            {
                privateMode.IsChecked = _privacy.IsPrivateMode;
                privacyStatus.Text = ex.Message;
            }
        }

        /// <summary>
        /// 仅在选定类别后读取策略，来源不可用时清空旧值并禁止操作。
        /// </summary>
        /// <param name="sender">类别选择框。</param>
        /// <param name="e">类别切换事件。</param>
        private async void ReadPolicy(object sender, SelectionChangedEventArgs e)
        {
            if (historyCategory.SelectedItem is not ComboBoxItem { Tag: HistoryCategory category })
                return;

            policyEditor.IsEnabled = false;
            recordHistory.IsChecked = keepForever.IsChecked = null;
            retentionDays.Clear();
            historyCategory.IsEnabled = false;
            privacyStatus.Text = "正在读取设置…";
            try
            {
                var result = await _privacy.GetPolicyAsync(category);
                if (!result.IsSuccess || result.Value is not { } policy)
                {
                    privacyStatus.Text = result.Message ?? "该类别暂不可用，无法读取设置或清除记录。";
                    return;
                }

                recordHistory.IsChecked = policy.Enabled;
                keepForever.IsChecked = !policy.RetentionDays.HasValue;
                retentionDays.Text = policy.RetentionDays?.ToString() ?? string.Empty;
                privacyStatus.Text = string.Empty;
                policyEditor.IsEnabled = true;
            }
            catch (OperationCanceledException)
            {
                privacyStatus.Text = "已取消读取设置。";
            }
            finally
            {
                historyCategory.IsEnabled = true;
            }
        }

        /// <summary>
        /// 校验输入后提交当前类别的记录开关和期限。
        /// </summary>
        /// <param name="sender">应用设置按钮。</param>
        /// <param name="e">单击事件。</param>
        private async void ApplyPolicy(object sender, RoutedEventArgs e)
        {
            if (historyCategory.SelectedItem is not ComboBoxItem { Tag: HistoryCategory category })
                return;

            int? days = null;
            if (keepForever.IsChecked != true)
            {
                if (!int.TryParse(retentionDays.Text, out int value) || value <= 0)
                {
                    privacyStatus.Text = "请输入正整数天数或选择长期保留。";
                    retentionDays.Focus();
                    return;
                }
                days = value;
            }

            var policy = new HistoryRetentionPolicy(recordHistory.IsChecked == true, days);
            historyCategory.IsEnabled = policyEditor.IsEnabled = false;
            try
            {
                var result = await _privacy.SetPolicyAsync(category, policy);
                privacyStatus.Text = result.IsSuccess ? "设置已应用。" : result.Message ?? "应用设置失败。";
            }
            catch (OperationCanceledException)
            {
                privacyStatus.Text = "已取消应用设置。";
            }
            finally
            {
                historyCategory.IsEnabled = policyEditor.IsEnabled = true;
            }
        }

        /// <summary>
        /// 请求宿主授权并清除当前类别的全部历史。
        /// </summary>
        /// <param name="sender">清除历史按钮。</param>
        /// <param name="e">单击事件。</param>
        private async void ClearHistory(object sender, RoutedEventArgs e)
        {
            if (historyCategory.SelectedItem is not ComboBoxItem { Tag: HistoryCategory category })
                return;

            historyCategory.IsEnabled = policyEditor.IsEnabled = false;
            try
            {
                var result = await _privacy.ClearHistoryAsync(category);
                privacyStatus.Text = result.IsSuccess ? "已清除此类历史。" : result.Message ?? "清除历史失败。";
            }
            catch (OperationCanceledException)
            {
                privacyStatus.Text = "已取消清除历史。";
            }
            finally
            {
                historyCategory.IsEnabled = policyEditor.IsEnabled = true;
            }
        }

        #endregion

        #region 设置导航

        /// <summary>
        /// 滚动到指定设置区域。
        /// </summary>
        /// <param name="sender">设置导航按钮。</param>
        /// <param name="e">单击事件。</param>
        private void ShowSection(object sender, RoutedEventArgs e)
        {
            if (sender is Button { CommandParameter: TextBlock section })
                settingsBar.ScrollToVerticalOffset(section.TranslatePoint(new Point(), settingsPanel).Y);
        }

        /// <summary>
        /// 根据当前显示的设置区域更新导航高亮。
        /// </summary>
        /// <param name="sender">设置内容滚动区域。</param>
        /// <param name="e">滚动事件。</param>
        private void SettingsBar_ScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            var (button, _) = GetTopTextBlock(navigationBar.Children, settingsPanel);
            if (button == null)
                return;

            button.Background = settingsNavigationLightBrushes;
            button.Foreground = Brushes.Black;
        }

        /// <summary>
        /// 找到离视口顶部最近的设置标题及其导航按钮。
        /// </summary>
        /// <param name="collection">设置导航按钮集合。</param>
        /// <param name="panel">设置内容面板。</param>
        /// <returns>当前按钮和标题，未完成绑定时可为空。</returns>
        private (Button?, TextBlock?) GetTopTextBlock(UIElementCollection collection, StackPanel panel)
        {
            TextBlock? textBlockResult = null;
            Button? buttonResult = null;
            double minDistance = double.MaxValue;
            foreach (UIElement child in collection)
            {
                if (child is not Button button)
                    continue;
                button.Background = Brushes.Transparent;
                button.Foreground = Brushes.White;
                if (button.CommandParameter is TextBlock block)
                {
                    // 计算区块顶部相对于内容面板的Y坐标
                    var transform = block.TransformToAncestor(panel);
                    var point = transform.Transform(new Point(0, 0));
                    double distance = Math.Abs(point.Y - settingsBar.VerticalOffset);

                    if (distance < minDistance)
                    {
                        minDistance = distance;
                        textBlockResult = block;
                        buttonResult = button;
                    }
                }
            }
            return (buttonResult, textBlockResult);
        }

        #endregion
    }
}
