namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 标识核心识别的原始调用来源。
/// </summary>
public enum CallerType
{
    /// <summary>
    /// 用户直接操作。
    /// </summary>
    User,

    /// <summary>
    /// 插件主动发起。
    /// </summary>
    Plugin,

    /// <summary>
    /// 内置助手。
    /// </summary>
    Assistant,

    /// <summary>
    /// 外部 Agent。
    /// </summary>
    ExternalAgent,
}

/// <summary>
/// 公开本次能力调用的只读身份及目标。
/// </summary>
public interface ICallContext
{
    /// <summary>
    /// 原始调用方标识。
    /// </summary>
    string CallerId { get; }

    /// <summary>
    /// 原始调用方类型。
    /// </summary>
    CallerType CallerType { get; }

    /// <summary>
    /// 调用方会话标识，与业务会话分开。
    /// </summary>
    string SessionId { get; }

    /// <summary>
    /// 直接发起调用的插件，宿主直接发起时为空。
    /// </summary>
    string? SourcePluginId { get; }

    /// <summary>
    /// 本次选定的提供者。
    /// </summary>
    string TargetPluginId { get; }

    /// <summary>
    /// 本次操作的稳定标识。
    /// </summary>
    string CapabilityId { get; }
}
