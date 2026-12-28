namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 描述用户决定是否退出时需要了解的插件状态。
/// </summary>
/// <param name="ActiveTasks">仍在执行的任务说明。</param>
/// <param name="UnsavedChanges">尚未保存的修改说明。</param>
/// <param name="Impact">退出对当前工作的影响。</param>
public sealed record PluginExitCheckResult(
    string? ActiveTasks = null, string? UnsavedChanges = null, string? Impact = null)
{
    /// <summary>
    /// 由宿主汇总检查结果时写入的实际插件标识。
    /// </summary>
    public string PluginId { get; init; } = string.Empty;
}
