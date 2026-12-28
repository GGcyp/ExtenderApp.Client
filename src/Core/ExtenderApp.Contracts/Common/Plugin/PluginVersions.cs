namespace ExtenderApp.Contracts;

/// <summary>
/// 构建工具和宿主共同支持的插件清单格式与宿主契约版本。
/// </summary>
public static class PluginVersions
{
    /// <summary>
    /// 当前支持的清单格式编号。
    /// </summary>
    public const int ManifestVersion = 1;

    /// <summary>
    /// 当前宿主的契约主次版本，与程序集版本独立。
    /// </summary>
    public static readonly Version HostContractVersion = new(1, 0);
}
