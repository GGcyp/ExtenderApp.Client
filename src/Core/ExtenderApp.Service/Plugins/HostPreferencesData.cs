using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 当前用户的默认提供者与首页布局偏好。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class HostPreferencesData : IDataRoot
{
    /// <summary>
    /// 宿主偏好文件用途。
    /// </summary>
    public static string Purpose => "providers";

    /// <summary>
    /// 按业务契约和操作唯一登记的默认提供者。
    /// </summary>
    [BinaryMember(1, IsRequired = true)]
    public List<DefaultProviderData> Entries { get; set; } = [];

    /// <summary>
    /// 插件首页每行显示列数。
    /// </summary>
    [BinaryMember(2, IsRequired = true)]
    public int PluginColumns { get; set; } = 4;

    /// <summary>
    /// 检查首页布局与默认提供者的业务约束。
    /// </summary>
    /// <returns>所有偏好均合法时返回真。</returns>
    public bool IsValidForStorage() => PluginService.ValidatePreferences(this);
}

/// <summary>
/// 单个公开业务操作的用户默认选择。
/// </summary>
[BinaryObject]
internal sealed class DefaultProviderData
{
    /// <summary>
    /// 稳定业务契约标识。
    /// </summary>
    [BinaryMember(1, IsRequired = true)]
    public string ContractId { get; set; } = string.Empty;

    /// <summary>
    /// 稳定操作标识。
    /// </summary>
    [BinaryMember(2, IsRequired = true)]
    public string OperationId { get; set; } = string.Empty;

    /// <summary>
    /// 用户选定的提供者标识。
    /// </summary>
    [BinaryMember(3, IsRequired = true)]
    public string PluginId { get; set; } = string.Empty;
}
