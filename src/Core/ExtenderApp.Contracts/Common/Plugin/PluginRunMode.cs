namespace ExtenderApp.Contracts;

/// <summary>
/// 指定插件的运行位置及宿主对进程的控制方式。
/// </summary>
public enum PluginRunMode
{
    /// <summary>
    /// 在宿主进程内运行。
    /// </summary>
    InProcess,

    /// <summary>
    /// 在受宿主管理的独立进程内运行。
    /// </summary>
    SeparateProcess,

    /// <summary>
    /// 由宿主启动外部程序，后续运行由外部程序自行管理。
    /// </summary>
    External
}
