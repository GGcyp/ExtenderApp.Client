namespace ExtenderApp.Contracts;

/// <summary>
/// 描述资源权限及其在业务参数中的取值位置，不保存调用时的资源值。
/// </summary>
public sealed record PluginResourceInfo
{
    /// <summary>
    /// 获取访问该资源所需的权限标识。
    /// </summary>
    public required string Permission { get; init; }

    /// <summary>
    /// 获取资源类型。
    /// </summary>
    public required ResourceType ResourceType { get; init; }

    /// <summary>
    /// 获取资源所属的业务参数名。
    /// </summary>
    public required string ParameterName { get; init; }

    /// <summary>
    /// 获取请求对象的公开属性名，空引用表示直接读取参数值。
    /// </summary>
    public string? PropertyName { get; init; }
}
