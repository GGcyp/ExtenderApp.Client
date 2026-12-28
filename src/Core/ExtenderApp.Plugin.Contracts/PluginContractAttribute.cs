namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 为公开业务接口声明稳定契约标识和主次版本。
/// </summary>
[AttributeUsage(AttributeTargets.Interface, Inherited = false)]
public sealed class PluginContractAttribute : Attribute
{
    /// <summary>
    /// 获取契约的稳定标识。
    /// </summary>
    public string Id { get; }

    /// <summary>
    /// 获取契约的主次版本。
    /// </summary>
    public string Version { get; }

    /// <summary>
    /// 指定业务契约身份和兼容版本。
    /// </summary>
    /// <param name="id">契约的稳定标识。</param>
    /// <param name="version">以点分隔的主版本和次版本。</param>
    public PluginContractAttribute(string id, string version)
    {
        Id = id;
        Version = version;
    }
}
