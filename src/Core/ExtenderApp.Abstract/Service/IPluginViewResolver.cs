using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Abstract;

/// <summary>
/// 由宿主界面层识别插件页面入口，运行时仍负责从插件作用域创建页面。
/// </summary>
public interface IPluginViewResolver
{
    /// <summary>
    /// 读取已启动插件声明的主页面类型。
    /// </summary>
    /// <param name="plugin">当前插件入口实例。</param>
    /// <returns>主页面类型，未声明界面时为空。</returns>
    Type? GetStartupViewType(IPlugin plugin);
}
