namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 公开能力声明和核心策略共用的权限标识。
/// </summary>
public static class PluginPermissions
{
    /// <summary>
    /// 查询播放状态
    /// </summary>
    public const string MediaStatus = "media.status";

    /// <summary>
    /// 暂停播放
    /// </summary>
    public const string MediaPause = "media.pause";

    /// <summary>
    /// 开始或继续播放
    /// </summary>
    public const string MediaPlay = "media.play";

    /// <summary>
    /// 查询记录
    /// </summary>
    public const string HistoryQuery = "history.query";

    /// <summary>
    /// 读取指定类别的保存策略，仅供宿主隐私管理使用。
    /// </summary>
    public const string HistoryPolicyRead = "history.policy.read";

    /// <summary>
    /// 调整指定类别的保存策略，仅供宿主隐私管理使用。
    /// </summary>
    public const string HistoryPolicyWrite = "history.policy.write";

    /// <summary>
    /// 清除指定类别的历史，仅供用户主动确认后使用。
    /// </summary>
    public const string HistoryClear = "history.clear";

    /// <summary>
    /// 浏览目录
    /// </summary>
    public const string DirectoryList = "directory.list";

    /// <summary>
    /// 读取文件
    /// </summary>
    public const string FileRead = "file.read";

    /// <summary>
    /// 新建下载
    /// </summary>
    public const string DownloadCreate = "download.create";

    /// <summary>
    /// 删除文件
    /// </summary>
    public const string FileDelete = "file.delete";

    /// <summary>
    /// 启动外部程序
    /// </summary>
    public const string ProgramExecute = "program.execute";

    /// <summary>
    /// 向外部传输文件
    /// </summary>
    public const string FileTransfer = "file.transfer";
}
