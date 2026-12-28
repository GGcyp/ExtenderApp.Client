using ExtenderApp.Contracts;

namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 在公开业务接口的方法上声明操作标识、权限要求和执行方式。
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class PluginCapabilityAttribute : Attribute
{
    /// <summary>
    /// 获取操作的稳定标识。
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// 获取执行操作所需的权限标识。
    /// </summary>
    public string[] Permissions { get; }

    /// <summary>
    /// 获取或设置操作的执行方式，默认直接返回业务结果。
    /// </summary>
    public PluginExecutionMode ExecutionMode { get; set; } = PluginExecutionMode.Immediate;

    /// <summary>
    /// 指定业务操作的稳定标识及所需权限。
    /// </summary>
    /// <param name="id">操作的稳定标识。</param>
    /// <param name="permissions">执行操作所需的权限标识。</param>
    public PluginCapabilityAttribute(string id, params string[] permissions)
    {
        Id = id;
        Permissions = permissions;
    }
}
