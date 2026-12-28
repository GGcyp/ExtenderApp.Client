namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 定义插件按需注册的异步启停服务，由宿主在插件作用域内调用。
/// </summary>
public interface IPluginLifecycle
{
    /// <summary>
    /// 在宿主交付业务请求前完成插件初始化。
    /// </summary>
    /// <param name="cancellationToken">宿主用于取消本次初始化的令牌。</param>
    /// <returns>表示初始化过程的异步任务。</returns>
    ValueTask StartAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 协调插件任务停止并完成必要保存，成功后由宿主释放插件作用域。
    /// </summary>
    /// <param name="cancellationToken">宿主用于取消本次停止操作的令牌。</param>
    /// <returns>表示停止和保存过程的异步任务。</returns>
    ValueTask StopAsync(CancellationToken cancellationToken);
}
