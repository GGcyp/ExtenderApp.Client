namespace ExtenderApp.Contracts;

/// <summary>
/// 定位当前 Windows 用户的本地资料，各目录由负责写入的模块按需创建。
/// </summary>
public static class UserDataDirectory
{
    /// <summary>
    /// 宿主资料专用的所有者标识，插件不得注册。
    /// </summary>
    public const string HostId = "extenderapp.host";

    /// <summary>
    /// 获取当前用户的 ExtenderApp 资料根目录。
    /// </summary>
    public static string RootPath { get; } = ResolveRootPath();

    /// <summary>
    /// 获取宿主设置和长期授权的资料目录。
    /// </summary>
    public static string HostPath { get; } = Path.Combine(RootPath, "host");

    /// <summary>
    /// 获取按稳定插件标识划分的资料目录。
    /// </summary>
    public static string PluginsPath { get; } = Path.Combine(RootPath, "plugins");

    /// <summary>
    /// 获取可重建缓存的目录。
    /// </summary>
    public static string CachePath { get; } = Path.Combine(RootPath, "cache");

    /// <summary>
    /// 获取诊断日志目录。
    /// </summary>
    public static string LogsPath { get; } = Path.Combine(RootPath, "logs");

    /// <summary>
    /// 检查一层目录，读取时不创建任何文件或目录。
    /// </summary>
    /// <param name="path">目录的绝对路径。</param>
    /// <param name="create">是否允许创建目录。</param>
    public static void CheckDirectory(string path, bool create)
    {
        if (create)
            Directory.CreateDirectory(path);
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new UnauthorizedAccessException("资料目录不可用或包含重解析点。");
    }

    /// <summary>
    /// 解析用户本地应用数据路径，避免无法定位时意外写入工作目录。
    /// </summary>
    /// <returns>当前用户的资料根目录绝对路径。</returns>
    private static string ResolveRootPath()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(local))
            throw new DirectoryNotFoundException("无法定位当前用户的本地应用数据目录。");

        return Path.Combine(local, "ExtenderApp");
    }
}
