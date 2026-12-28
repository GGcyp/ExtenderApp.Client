namespace ExtenderApp.Contracts;

/// <summary>
/// 描述插件公开操作的一个参数。
/// </summary>
public sealed class PluginParameterInfo
{
    /// <summary>
    /// 获取接口声明中的参数名。
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// 获取参数的类型名称。
    /// </summary>
    public required string Type { get; init; }
}
