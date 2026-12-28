using System.IO;
using System.Windows;
using ExtenderApp.History.Contracts;
using CommunityToolkit.Mvvm.Input;
using ExtenderApp.Media.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;
using ExtenderApp.Torrents.Contracts;
using ExtenderApp.ViewModels;
using ExtenderApp.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace ExtenderApp.FileManager;

/// <summary>
/// 提供本机浏览和已选文件的交接入口。
/// </summary>
[PluginProvider(typeof(IBrowseHistoryProvider))]
[PluginProvider(typeof(IHistoryPolicyProvider))]
internal sealed class FileManagerStartup : IPlugin, IPluginView, IPluginBackup
{
    public Type StartType => typeof(FileManagerView);

    /// <summary>
    /// 声明浏览设置和可选择的文件访问记录。
    /// </summary>
    /// <param name="registry">宿主资料备份登记入口。</param>
    public void ConfigureBackup(IBackupRegistry registry)
    {
        registry.Add<BrowseSettingsData>("浏览策略", true);
        registry.Add<BrowseHistoryData>("文件浏览历史", false);
    }

    /// <summary>
    /// 注册本次浏览页面与页面模型。
    /// </summary>
    /// <param name="services">插件作用域的服务集合。</param>
    public void AddService(IServiceCollection services)
    {
        services.AddSingleton<BrowseHistory>();
        services.AddSingleton<IPluginLifecycle>(provider => provider.GetRequiredService<BrowseHistory>());
        services.AddSingleton<IBrowseHistoryProvider>(provider => provider.GetRequiredService<BrowseHistory>());
        services.AddSingleton<IHistoryPolicyProvider>(provider => provider.GetRequiredService<BrowseHistory>());
        services.AddView<FileManagerView, FileManagerViewModel>();
        services.AddViewModel<FileManagerViewModel>();
    }
}

/// <summary>
/// 本机文件浏览页面。
/// </summary>
public partial class FileManagerView : ExtenderAppView
{
    /// <summary>
    /// 初始化文件列表与交接按钮。
    /// </summary>
    public FileManagerView() => InitializeComponent();
}

/// <summary>
/// 仅保留当前页面的目录和选择，文件交接委托给获授权的业务契约。
/// </summary>
internal sealed class FileManagerViewModel : ExtenderAppViewModel
{
    /// <summary>
    /// 提供逐次授权的本地能力代理。
    /// </summary>
    private readonly ICapabilityService _capabilities;

    /// <summary>
    /// 当前插件的文件浏览记录。
    /// </summary>
    private readonly BrowseHistory _history;


    public AsyncRelayCommand<FileSystemInfo> Relocate { get; }
    public AsyncRelayCommand Recent { get; }
    public DirectoryInfo? Folder { get; private set; }
    public FileSystemInfo[] Items { get; private set; } = [];
    public string? Status { get; private set; }
    public RelayCommand Browse { get; }
    public RelayCommand Parent { get; }
    public AsyncRelayCommand<FileSystemInfo> Open { get; }

    /// <summary>
    /// 注册用户主动浏览和打开文件的操作，不自动访问任何目录。
    /// </summary>
    /// <param name="context">宿主提供的插件上下文。</param>
    /// <param name="history">插件拥有的文件浏览记录。</param>
    public FileManagerViewModel(IPluginContext context, BrowseHistory history)
    {
        _history = history;
        Recent = new(async () =>
        {
            var result = await _history.QueryAsync(HistoryCategory.Browse, null, null, 100);
            if (!result.IsSuccess || IsDisposed)
                return;
            Folder = null;
            Items = result.Value!.Select(entry => (FileSystemInfo)new FileInfo(entry.FilePath!)).ToArray();
            Status = $"最近浏览 · 共 {Items.Length} 项";
            OnPropertyChanged(nameof(Folder));
            OnPropertyChanged(nameof(Items));
            OnPropertyChanged(nameof(Status));
        });
        _capabilities = context.Capabilities;
        Browse = new(() =>
        {
            var picker = new OpenFolderDialog { Title = "选择本机文件夹", AddToRecent = false };
            if (picker.ShowDialog() == true)
                Navigate(new DirectoryInfo(picker.FolderName));
        });
        Parent = new(() => { if (Folder?.Parent is { } parent) Navigate(parent); });
        Open = new(OpenAsync);
        Relocate = new(RelocateAsync);
    }

    /// <summary>
    /// 允许用户从最近浏览列表重新指定原文件，不移动或删除任何文件。
    /// </summary>
    /// <param name="item">最近浏览中选中的记录。</param>
    /// <returns>重新定位与页面刷新任务。</returns>
    private async Task RelocateAsync(FileSystemInfo? item)
    {
        if (Folder != null || item is not FileInfo file)
        {
            Status = "请先在最近浏览中选择文件。";
            OnPropertyChanged(nameof(Status));
            return;
        }
        var picker = new OpenFileDialog { Title = "重新定位浏览记录", FileName = file.Name, AddToRecent = false };
        if (picker.ShowDialog() != true || MessageBox.Show($"将 {file.FullName} 的浏览记录改为 {picker.FileName}？",
            "重新定位", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        try
        {
            var result = await _history.RelocateAsync(file.FullName, new FileInfo(picker.FileName));
            if (result.IsSuccess && !IsDisposed)
                await Recent.ExecuteAsync(null);
            else
                Status = result.Message;
        }
        catch (Exception error)
        {
            Status = error.Message;
        }
        OnPropertyChanged(nameof(Status));
    }

    /// <summary>
    /// 读取用户选定的本机目录，失败时保留原列表。
    /// </summary>
    /// <param name="directory">用户选择的目录。</param>
    private void Navigate(DirectoryInfo directory)
    {
        try
        {
            if (new Uri(directory.FullName).IsUnc || new DriveInfo(directory.Root.FullName).DriveType == DriveType.Network ||
                directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("请选择本机普通目录。");
            Items = directory.EnumerateFileSystemInfos().OrderByDescending(item => item is DirectoryInfo)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            Folder = directory;
            OnPropertyChanged(nameof(Items));
            OnPropertyChanged(nameof(Folder));
            Status = $"共 {Items.Length} 项";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = e.Message;
        }
        OnPropertyChanged(nameof(Status));
    }

    /// <summary>
    /// 进入目录、读取本机种子元数据或打开已选媒体。
    /// </summary>
    /// <param name="item">当前选中的文件或目录。</param>
    /// <returns>等待目标业务返回结果的任务。</returns>
    private async Task OpenAsync(FileSystemInfo? item)
    {
        if (item is DirectoryInfo directory)
        {
            Navigate(directory);
            return;
        }
        if (item is not FileInfo file)
            return;
        try
        {
            if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("请选择可访问的本机普通文件。");
            var visit = await _history.VisitAsync(file.FullName);
            if (IsDisposed)
                return;
            if (!visit.IsSuccess)
                System.Windows.MessageBox.Show(visit.Message, "浏览记录未保存");
            if (file.Extension.Equals(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                var result = await _capabilities.Get<ITorrentService>().PreviewAsync(file.FullName);
                Status = result.IsSuccess ? "已打开种子预览，尚未下载。" : result.Message;
            }
            else
            {
                var result = await _capabilities.Get<IMediaPlayer>().OpenAsync(new(file.FullName, true, true));
                Status = result.IsSuccess ? "已打开媒体。" : result.Message;
            }
        }
        catch (Exception error)
        {
            Status = error.Message;
        }
        if (!IsDisposed)
            OnPropertyChanged(nameof(Status));
    }
}
