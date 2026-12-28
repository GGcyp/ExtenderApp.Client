using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;

namespace ExtenderApp.MainViews;

/// <summary>
/// 在宿主的 WPF 界面层识别可选的插件页面契约。
/// </summary>
internal sealed class PluginViewResolver : IPluginViewResolver
{
    /// <summary>
    /// 获取插件声明的启动页面，不保存入口或页面实例。
    /// </summary>
    /// <param name="plugin">已启动的插件入口。</param>
    /// <returns>插件启动页面类型，后台插件返回空。</returns>
    public Type? GetStartupViewType(IPlugin plugin) => (plugin as IPluginView)?.StartType;
}
