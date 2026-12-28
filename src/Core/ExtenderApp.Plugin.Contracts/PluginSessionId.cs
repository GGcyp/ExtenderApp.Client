namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 标识插件维护的业务会话，与调用方的授权会话独立。
/// </summary>
/// <param name="PluginId">创建并维护会话的插件标识。</param>
/// <param name="SessionId">提供者生成的非空会话标识。</param>
public readonly record struct PluginSessionId(string PluginId, Guid SessionId);
