using ExtenderApp.Agent;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.Assistant;

/// <summary>
/// 本端默认模型与单次推理限制，凭据只在用户当前页面内使用。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class ModelSettingsData : IDataRoot
{
    public static string Purpose => "settings";

    /// <summary>
    /// 校验模型服务地址、名称及输出上限。
    /// </summary>
    /// <returns>配置完整时返回真。</returns>
    public bool IsValidForStorage() => IsValid(this);

    [BinaryMember(1, IsRequired = true)]
    public string Endpoint { get; set; } = "";

    [BinaryMember(2, IsRequired = true)]
    public string ModelId { get; set; } = "";

    [BinaryMember(3, IsRequired = true)]
    public int OutputLimit { get; set; } = 2048;

    /// <summary>
    /// 统一验证配置与备份，不接受内嵌认证字段或查询参数。
    /// </summary>
    /// <param name="settings">用户设置。</param>
    /// <returns>模型和服务地址可用于创建客户端时返回真。</returns>
    internal static bool IsValid(ModelSettingsData settings) =>
        settings is { OutputLimit: > 0 } && !string.IsNullOrWhiteSpace(settings.ModelId) &&
        !settings.ModelId.Any(char.IsControl) && Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out var uri) &&
        CompatibleProvider.IsSupported(uri);
}
