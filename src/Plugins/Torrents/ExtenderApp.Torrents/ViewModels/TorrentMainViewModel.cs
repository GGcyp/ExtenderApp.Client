using ExtenderApp.Torrents.Contracts;
using ExtenderApp.ViewModels;

namespace ExtenderApp.Torrents.ViewModels;

/// <summary>
/// 保存本次添加前的临时选择，离页取消元数据请求，不停止已受理任务。
/// </summary>
internal sealed class TorrentMainViewModel : ExtenderAppViewModel
{
    internal TorrentModel Model { get; }
    internal CancellationTokenSource? Preview { get; set; }
    internal TorrentMetadata? Metadata { get; set; }
    internal byte[]? MagnetBytes { get; set; }

    /// <summary>
    /// 绑定插件作用域内已加载的下载任务。
    /// </summary>
    /// <param name="model">插件拥有的任务模型。</param>
    public TorrentMainViewModel(TorrentModel model) => Model = model;

    /// <summary>
    /// 页面释放时取消预览，操作完成后由发起方释放令牌。
    /// </summary>
    protected override void DisposeManagedResources() => Preview?.Cancel();
}
