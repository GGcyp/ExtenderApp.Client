namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 由桌面插件入口声明用户可以手动备份的资料，宿主限定在该插件目录。
/// </summary>
public interface IPluginBackup
{
    /// <summary>
    /// 列出业务根资料和独立的恢复文件类型。
    /// </summary>
    /// <param name="registry">当前插件的声明入口。</param>
    void ConfigureBackup(IBackupRegistry registry);
}

/// <summary>
/// 不接收任意目录、授权记录或凭据的备份声明入口。
/// </summary>
public interface IBackupRegistry
{
    /// <summary>
    /// 以根类型声明的用途登记单份资料。
    /// </summary>
    /// <typeparam name="T">版本化的当前业务根类型。</typeparam>
    /// <param name="title">用户看到的资料说明。</param>
    /// <param name="includeByDefault">首次展示时是否勾选。</param>
    void Add<T>(string title, bool includeByDefault = false) where T : IDataRoot;

    /// <summary>
    /// 单独登记 BT 标准种子。
    /// </summary>
    void AddTorrentMetadata();

    /// <summary>
    /// 单独登记 BT 引擎续传文件。
    /// </summary>
    void AddEngineRecovery();
}
