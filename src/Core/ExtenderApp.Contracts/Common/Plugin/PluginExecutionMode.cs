namespace ExtenderApp.Contracts;

/// <summary>
/// 指定业务操作返回结果的方式。
/// </summary>
public enum PluginExecutionMode
{
    /// <summary>
    /// 直接返回操作的业务结果。
    /// </summary>
    Immediate,

    /// <summary>
    /// 提交后台任务并返回可供跟踪的任务标识。
    /// </summary>
    BackgroundTask
}
