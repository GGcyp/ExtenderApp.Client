namespace ExtenderApp.Abstract;

/// <summary>
/// 手动备份中的一类独立资料。
/// </summary>
/// <param name="Id">宿主根据归属计算的稳定标识。</param>
/// <param name="Title">资料说明。</param>
/// <param name="Selected">是否建议用户默认选取。</param>
public sealed record BackupOption(string Id, string Title, bool Selected);

/// <summary>
/// 单个归档文件的校验结果和计划操作。
/// </summary>
/// <param name="Name">归档内的逻辑名称。</param>
/// <param name="Target">本机核对后的绝对目标路径。</param>
/// <param name="Status">恢复操作或无法恢复的具体原因。</param>
/// <param name="CanRestore">是否允许用户确认恢复。</param>
/// <param name="Overwrite">是否将替换用户明确选择的已有应用资料或原件。</param>
/// <param name="Original">预览时目标原件的文件标识和内容摘要。</param>
public sealed record RestoreItem(string Name, string Target, string Status, bool CanRestore, bool Overwrite = false,
    string? Original = null);

/// <summary>
/// 绑定已检查清单及目标的恢复预览。
/// </summary>
/// <param name="Archive">本次归档路径。</param>
/// <param name="Digest">清单摘要。</param>
/// <param name="UserFolder">用户选定的媒体与下载原件恢复目录。</param>
/// <param name="Summary">来源、时间及未包含项。</param>
/// <param name="Items">各文件独立的恢复建议。</param>
public sealed record RestorePreview(string Archive, string Digest, string? UserFolder, string Summary, RestoreItem[] Items);

/// <summary>
/// 仅供宿主设置界面使用的手动备份与恢复入口。
/// </summary>
public interface IBackupService
{
    /// <summary>
    /// 读取已启用插件的备份声明，不启动业务。
    /// </summary>
    /// <param name="token">取消令牌。</param>
    /// <returns>可供选择的资料。</returns>
    Task<BackupOption[]> ListAsync(CancellationToken token);

    /// <summary>
    /// 创建用户选定范围的独立 ZIP 包，保留期仅作记录。
    /// </summary>
    /// <param name="archive">新的归档文件路径。</param>
    /// <param name="selected">用户勾选的资料。</param>
    /// <param name="originals">用户单独选择的下载或媒体原件。</param>
    /// <param name="keepDays">保留天数，空表示长期保留。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>实际包含项和未备份原因。</returns>
    Task<string> CreateAsync(string archive, string[] selected, string[] originals, int? keepDays, CancellationToken token);

    /// <summary>
    /// 在写入前校验清单、内容、归属、兼容性与目标冲突。
    /// </summary>
    /// <param name="archive">现有 ZIP 路径。</param>
    /// <param name="userFolder">用户为原件选择的新目录。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>供用户逐项确认的预览。</returns>
    Task<RestorePreview> PreviewAsync(string archive, string? userFolder, CancellationToken token);

    /// <summary>
    /// 重新核对预览并恢复用户确认的文件。
    /// </summary>
    /// <param name="preview">用户已查阅的预览。</param>
    /// <param name="selected">确认恢复的文件。</param>
    /// <param name="overwrite">用户是否另行同意覆盖预览中的原件。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>逐项恢复结果。</returns>
    Task<string> RestoreAsync(RestorePreview preview, string[] selected, bool overwrite, CancellationToken token);
}
