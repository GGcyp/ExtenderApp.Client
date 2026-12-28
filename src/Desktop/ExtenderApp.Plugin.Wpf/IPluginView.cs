namespace ExtenderApp.Plugin.Contracts.Views;

/// <summary>
/// 定义可选的 WPF 插件启动页面契约。
/// </summary>
public interface IPluginView
{
    /// <summary>
    /// 获取插件的启动页面类型。
    /// </summary>
    Type StartType { get; }
}
