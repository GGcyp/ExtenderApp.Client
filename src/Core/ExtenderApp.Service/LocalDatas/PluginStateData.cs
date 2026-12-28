using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 宿主插件启停选择，仅保存用户明确确认的选择。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class PluginStateData : IDataRoot
{
    /// <summary>
    /// 宿主资料用途，不参与帧编码。
    /// </summary>
    public static string Purpose => "plugins";

    /// <summary>
    /// 首次创建时为空，读取已有资料时不可缺失。
    /// </summary>
    [BinaryMember(1, IsRequired = true)]
    public List<PluginStateEntryData> Entries { get; set; } = [];

    /// <summary>
    /// 检查授权发布者与插件标识的唯一性。
    /// </summary>
    /// <returns>所有选择均合法且不重复时返回真。</returns>
    public bool IsValidForStorage() => PluginService.ValidatePluginState(this);
}

/// <summary>
/// 宿主插件启停选择中的单条记录。
/// </summary>
[BinaryObject]
internal sealed class PluginStateEntryData
{
    /// <summary>
    /// 验签确认的稳定发布者标识。
    /// </summary>
    [BinaryMember(1, IsRequired = true)]
    public string PublisherId { get; set; } = string.Empty;

    /// <summary>
    /// 稳定插件标识。
    /// </summary>
    [BinaryMember(2, IsRequired = true)]
    public string PluginId { get; set; } = string.Empty;

    /// <summary>
    /// 用户明确选择启用或停用。
    /// </summary>
    [BinaryMember(3, IsRequired = true)]
    public bool Enabled { get; set; }
}
