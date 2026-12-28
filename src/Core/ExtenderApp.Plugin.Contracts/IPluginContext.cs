namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 提供宿主为当前插件登记的身份和部署目录。
/// </summary>
public interface IPluginContext
{
    /// <summary>
    /// 获取插件清单中的稳定标识。
    /// </summary>
    string PluginId { get; }

    /// <summary>
    /// 获取插件部署目录的完整路径。
    /// </summary>
    string PluginDirectory { get; }

    /// <summary>
    /// 获取当前能力调用的只读上下文，未执行能力时为空。
    /// </summary>
    ICallContext? CurrentCall { get; }

    /// <summary>
    /// 获取当前插件的能力代理入口。
    /// </summary>
    ICapabilityService Capabilities { get; }

    /// <summary>
    /// 获取归属于本次插件运行的事件入口。
    /// </summary>
    IPluginEventBus Events { get; }
}
