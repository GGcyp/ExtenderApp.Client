namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 标识提供者已受理的后台任务。受理成功后，原调用令牌不再控制任务的执行。
/// </summary>
/// <param name="PluginId">实际受理并维护任务的插件标识。</param>
/// <param name="TaskId">提供者生成的非空任务标识。</param>
public readonly record struct PluginTaskId(string PluginId, Guid TaskId);
