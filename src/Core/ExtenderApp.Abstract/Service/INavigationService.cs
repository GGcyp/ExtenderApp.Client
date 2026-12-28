using ExtenderApp.Plugin.Contracts;
namespace ExtenderApp.Abstract
{
    /// <summary>
    /// 导航服务接口
    /// </summary>
    public interface INavigationService
    {
        /// <summary>
        /// 当前视图接口
        /// </summary>
        IView? CurrentView { get; }

        /// <summary>
        /// 在界面线程打开已启动插件的入口页面。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <returns>成功打开页面时返回真，插件没有页面或切换需要等待当前页面回调自身结束时返回假。</returns>
        Task<bool> NavigateToPluginAsync(string pluginId);

        /// <summary>
        /// 请求关闭当前页面，停止页面事件并在执行中的回调结束后释放页面专属资源。
        /// </summary>
        /// <param name="pluginId">限于指定插件，省略时关闭当前页面。</param>
        /// <returns>事件回调内部仅等待请求受理，其他调用方等待页面清理完成。</returns>
        Task ClosePageAsync(string? pluginId = null);

        /// <summary>
        /// 当前视图更改时触发的事件
        /// </summary>
        event EventHandler? CurrentViewChanged;
    }
}
