namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 指定事件处理方法开始执行的线程。
/// </summary>
public enum PluginEventThread
{
    /// <summary>
    /// 沿用发布线程。
    /// </summary>
    PublisherThread,

    /// <summary>
    /// 切换到宿主界面线程。
    /// </summary>
    UIThread,

    /// <summary>
    /// 使用后台线程。
    /// </summary>
    BackgroundThread
}

/// <summary>
/// 在已运行插件间传递受权限限制的即时通知。
/// </summary>
public interface IDesktopPluginEventBus : IPluginEventBus
{
    /// <summary>
    /// 获取当前插件页面专属的事件入口，页面关闭后入口及其订阅失效。
    /// </summary>
    /// <returns>仅在本次页面生存期内有效的事件入口。</returns>
    IDesktopPluginEventBus ForPage();

    /// <summary>
    /// 使用当前插件对同一发布者已有的会话授权注册通知处理方法。每次回调前重新核对授权。
    /// </summary>
    /// <typeparam name="TEvent">待接收的公开事件类型。</typeparam>
    /// <param name="handler">接收通知及本次回调取消令牌的异步处理方法。</param>
    /// <param name="thread">处理方法开始执行的线程。</param>
    /// <returns>释放时跳过未开始的投递，允许已开始的回调结束的订阅凭据。</returns>
    IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler,
        PluginEventThread thread) where TEvent : notnull;
}
