namespace ExtenderApp.Contracts;

/// <summary>
/// 桌面启动所需的清单字段，与公共元数据从同一份 JSON 读取。
/// </summary>
public struct DesktopPluginInfo
{
    /// <summary>
    /// 桌面宿主与发布工具支持的清单格式。
    /// </summary>
    public const int ManifestVersion = 1;

    /// <summary>
    /// 当前宿主支持的契约版本。
    /// </summary>
    public static readonly Version HostContractVersion = new(1, 0);

    /// <summary>
    /// 插件运行方式。
    /// </summary>
    public PluginRunMode? RunMode { get; set; }

    /// <summary>
    /// 插件入口文件。
    /// </summary>
    public string? Startup { get; set; }

    /// <summary>
    /// 插件私有依赖目录。
    /// </summary>
    public string? Pack { get; set; }

    /// <summary>
    /// 插件图标。
    /// </summary>
    public string? Icon { get; set; }

    /// <summary>
    /// 校验运行方式、入口文件及私有依赖目录。
    /// </summary>
    public readonly void Validate()
    {
        if (RunMode is not { } mode || !Enum.IsDefined(mode))
            throw new InvalidDataException("运行方式 RunMode 缺失或无效。");
        if (string.IsNullOrWhiteSpace(Startup))
            throw new InvalidDataException("缺少插件入口 Startup。");
        if (mode == PluginRunMode.InProcess && (Startup.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !Startup.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || Startup.Length == 4))
            throw new InvalidDataException("Startup 必须是插件目录内的入口 DLL 文件名。");
        if (Pack != null && (string.IsNullOrWhiteSpace(Pack) || Path.IsPathRooted(Pack) ||
            Pack.Split('/', '\\').Any(part => part.TrimEnd() is "" or "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)))
            throw new InvalidDataException("Pack 必须是插件目录内的相对路径。");
    }
}
