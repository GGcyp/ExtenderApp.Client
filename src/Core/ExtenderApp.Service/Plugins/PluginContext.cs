using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 从宿主已登记的插件详情中提供当前插件的上下文。
/// </summary>
internal sealed class PluginContext : IPluginContext
{
    /// <summary>
    /// 宿主已完成清单校验和目录登记的插件详情。
    /// </summary>
    private readonly PluginDetails _details;

    /// <summary>
    /// 为指定插件创建上下文。
    /// </summary>
    /// <param name="details">宿主已登记的插件详情。</param>
    /// <param name="capabilities">本次运行的能力代理入口。</param>
    /// <param name="events">本次运行的事件入口。</param>
    public PluginContext(PluginDetails details, ICapabilityService capabilities, IPluginEventBus events)
    {
        _details = details;
        Capabilities = capabilities;
        Events = events;
    }

    /// <summary>
    /// 获取本次运行的能力代理入口。
    /// </summary>
    public ICapabilityService Capabilities { get; }

    /// <summary>
    /// 获取本次运行的事件入口。
    /// </summary>
    public IPluginEventBus Events { get; }

    /// <summary>
    /// 获取插件清单中的稳定标识。
    /// </summary>
    public string PluginId => _details.Id!;

    /// <summary>
    /// 获取插件部署目录的完整路径。
    /// </summary>
    public string PluginDirectory => _details.PluginFolderPath!;

    /// <summary>
    /// 仅向本次调用的目标插件公开当前上下文。
    /// </summary>
    public ICallContext? CurrentCall => CallContext.Current is { } call && call.TargetPluginId == PluginId ? call : null;
}
