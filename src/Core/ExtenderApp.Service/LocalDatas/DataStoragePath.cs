using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 将资料所有者及用途限定为用户资料根目录下的固定路径段。
/// </summary>
internal static class DataStoragePath
{
    /// <summary>
    /// 核对宿主保留标识或合法的插件标识。
    /// </summary>
    /// <param name="ownerId">资料所有者。</param>
    /// <returns>所有者标识是否有效。</returns>
    internal static bool IsValidOwner(string ownerId) =>
        ownerId == UserDataDirectory.HostId || PluginInfo.IsValidId(ownerId);

    /// <summary>
    /// 用途只能以小写字母开头，后续允许小写字母、数字和短横线，排除设备名并为最大正整数版本的备份后缀预留空间。
    /// </summary>
    /// <param name="purpose">不含扩展名的资料用途。</param>
    /// <returns>用途能否作为独立文件名。</returns>
    internal static bool IsValidPurpose(string purpose)
    {
        if (string.IsNullOrEmpty(purpose) || purpose.Length > 255 - ".v2147483647.dat.bak".Length ||
            !char.IsAsciiLetterLower(purpose[0]) ||
            purpose is "con" or "prn" or "aux" or "nul")
            return false;
        if (purpose.Length == 4 && purpose[3] is >= '1' and <= '9' &&
            (purpose.StartsWith("com", StringComparison.Ordinal) || purpose.StartsWith("lpt", StringComparison.Ordinal)))
            return false;
        foreach (char c in purpose)
        {
            if (!char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')
                return false;
        }
        return true;
    }

    /// <summary>
    /// 根据已登记的身份和资料用途定位目标，拒绝超出 Windows 单个路径段长度的名称。
    /// </summary>
    /// <param name="ownerId">宿主或插件标识。</param>
    /// <param name="purpose">资料用途。</param>
    /// <returns>目标绝对路径，标识无效时为空。</returns>
    internal static string? Resolve(string ownerId, string purpose)
    {
        if (!IsValidOwner(ownerId) || !IsValidPurpose(purpose))
            return null;

        return Path.Combine(GetOwnerDirectory(ownerId), purpose + ".dat");
    }

    /// <summary>
    /// 获取已校验身份对应的唯一资料目录，用于定位文件和等待收尾。
    /// </summary>
    /// <param name="ownerId">已校验的宿主或插件标识。</param>
    /// <returns>所属资料目录的绝对路径。</returns>
    internal static string GetOwnerDirectory(string ownerId) =>
        ownerId == UserDataDirectory.HostId
            ? UserDataDirectory.HostPath
            : Path.Combine(UserDataDirectory.PluginsPath, ownerId);

    /// <summary>
    /// 从资料根目录逐级核对访问路径，拒绝经过符号链接或联接点。
    /// </summary>
    /// <param name="ownerId">已校验的所有者标识。</param>
    /// <param name="path">由本类计算的目标文件路径。</param>
    /// <param name="create">是否按需创建写入目录。</param>
    internal static void PrepareDirectory(string ownerId, string path, bool create)
    {
        UserDataDirectory.CheckDirectory(UserDataDirectory.RootPath, create);
        if (ownerId != UserDataDirectory.HostId)
            UserDataDirectory.CheckDirectory(UserDataDirectory.PluginsPath, create);
        UserDataDirectory.CheckDirectory(Path.GetDirectoryName(path)!, create);
    }
}
