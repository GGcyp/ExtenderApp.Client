namespace ExtenderApp.Services;

/// <summary>
/// 描述宿主对单个插件的启用和运行状态。
/// </summary>
internal enum PluginState
{
    /// <summary>
    /// 已停用，拒绝启动请求。
    /// </summary>
    Disabled,

    /// <summary>
    /// 已启用，等待首次请求。
    /// </summary>
    Enabled,

    /// <summary>
    /// 正在执行共享初始化。
    /// </summary>
    Starting,

    /// <summary>
    /// 初始化成功，可使用插件服务。
    /// </summary>
    Running,

    /// <summary>
    /// 正在停止，拒绝新请求。
    /// </summary>
    Stopping,

    /// <summary>
    /// 停止或清理失败，保留待处理资源。
    /// </summary>
    StopFailed
}
