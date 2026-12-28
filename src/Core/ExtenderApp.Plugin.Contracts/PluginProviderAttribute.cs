namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 在插件入口类上声明当前插件对外提供的业务契约。
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class PluginProviderAttribute : Attribute
{
    /// <summary>
    /// 获取插件提供的公开业务接口类型。
    /// </summary>
    public Type ContractType { get; }

    /// <summary>
    /// 声明插件提供指定业务接口中的公开操作。
    /// </summary>
    /// <param name="contractType">插件提供的公开业务接口类型。</param>
    public PluginProviderAttribute(Type contractType)
    {
        ContractType = contractType;
    }
}
