using ExtenderApp.Abstract;
using ExtenderApp.Common;
using ExtenderApp.Views;
using System.Collections.ObjectModel;

namespace ExtenderApp.MainViews.Windows;

/// <summary>
/// 在创建主窗前完成视图服务初始化。
/// </summary>
internal class MainViewHostedService : StartupExecute
{
    /// <summary>
    /// 宿主格式化器注册表。
    /// </summary>
    private readonly IBinaryFormatterStore _formatters;

    /// <summary>
    /// 接收视图所需的注册表。
    /// </summary>
    /// <param name="formatters">格式化器注册表。</param>
    public MainViewHostedService(IBinaryFormatterStore formatters)
    {
        _formatters = formatters;
    }

    /// <summary>
    /// 注册可观察集合的格式化器。
    /// </summary>
    /// <returns>注册完成任务。</returns>
    public override ValueTask ExecuteAsync()
    {
        _formatters.AddFormatter(typeof(ObservableCollection<>), typeof(ObservableCollectionFormatter<>));
        return ValueTask.CompletedTask;
    }
}
