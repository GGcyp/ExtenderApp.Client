namespace ExtenderApp.Contracts;

/// <summary>
/// 标识公开操作所涉及的授权资源类型。
/// </summary>
public enum ResourceType
{
    /// <summary>
    /// 文件路径。
    /// </summary>
    File,

    /// <summary>
    /// 目录路径。
    /// </summary>
    Directory,

    /// <summary>
    /// 后台任务标识。
    /// </summary>
    Task,

    /// <summary>
    /// 播放等业务会话标识，与调用方的授权会话区分。
    /// </summary>
    Session,

    /// <summary>
    /// 插件稳定标识。
    /// </summary>
    Plugin,

    /// <summary>
    /// 历史记录类别。
    /// </summary>
    History
}
