using ExtenderApp.Contracts;

namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 在业务参数或事件类型上声明资源权限，直接读取业务参数或读取指定的公开属性。
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Class | AttributeTargets.Struct, AllowMultiple = true, Inherited = false)]
public sealed class PluginResourceAttribute : Attribute
{
    /// <summary>
    /// 获取访问资源所需的权限标识。
    /// </summary>
    public string Permission { get; }

    /// <summary>
    /// 获取资源类型。
    /// </summary>
    public ResourceType ResourceType { get; }

    /// <summary>
    /// 获取公开属性名，空引用表示直接读取参数值。
    /// </summary>
    public string? PropertyName { get; }

    /// <summary>
    /// 指定资源权限、类型和可选的取值属性。
    /// </summary>
    /// <param name="permission">访问资源所需的权限标识。</param>
    /// <param name="resourceType">授权资源的类型。</param>
    /// <param name="propertyName">请求对象上可公开读取的属性名。</param>
    public PluginResourceAttribute(string permission, ResourceType resourceType, string? propertyName = null)
    {
        Permission = permission;
        ResourceType = resourceType;
        PropertyName = propertyName;
    }
}
