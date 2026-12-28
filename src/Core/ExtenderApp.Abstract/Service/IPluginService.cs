using ExtenderApp.Contracts;

namespace ExtenderApp.Abstract
{
    /// <summary>
    /// 按清单发现插件和能力，并管理插件加载与卸载。
    /// </summary>
    public interface IPluginService
    {
        /// <summary>
        /// 获取首次发现时需要在首页显示的目录和错误原因。
        /// </summary>
        string? DiscoveryErrors { get; }

        /// <summary>
        /// 根据稳定标识查询插件。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <returns>已登记的插件详情，未找到时返回空引用。</returns>
        PluginDetails? GetPluginDetails(string pluginId);

        /// <summary>
        /// 查询声明指定操作的所有插件，不加载插件或授予调用权限。
        /// </summary>
        /// <param name="capabilityId">操作的稳定标识。</param>
        /// <returns>声明该操作的所有已登记插件。</returns>
        IEnumerable<PluginDetails> GetCapabilityProviders(string capabilityId);

        /// <summary>
        /// 按需启动已启用的插件，复用该插件正在进行的初始化和已运行的实例。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <param name="cancellationToken">取消当前请求的等待，不取消其他调用方的启动。</param>
        /// <returns>表示本次启动等待过程的任务。</returns>
        Task LoadPluginAsync(string pluginId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 允许插件在下次请求时启动。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <param name="cancellationToken">保存前的取消信号。</param>
        /// <returns>启用选择提交并恢复按需启动资格的任务。</returns>
        Task EnablePluginAsync(string pluginId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 查询插件当前是否可接受请求。
        /// </summary>
        /// <param name="pluginId">已登记的稳定插件标识。</param>
        /// <returns>插件可按需启动或正在运行时返回真。</returns>
        bool IsPluginEnabled(string pluginId);

        /// <summary>
        /// 返回宿主核对的发布者身份。
        /// </summary>
        /// <param name="pluginId">已登记的稳定插件标识。</param>
        /// <returns>正式发行的稳定发布者标识，未签名的本地调试包为空。</returns>
        string? GetPublisherId(string pluginId);

        /// <summary>
        /// 查询用户为指定契约操作设置的默认插件。
        /// </summary>
        /// <param name="contractId">契约标识。</param>
        /// <param name="operationId">操作标识。</param>
        /// <returns>默认提供者标识，未设置时为空。</returns>
        string? GetDefaultProvider(string contractId, string operationId);

        /// <summary>
        /// 根据用户选择设置或清除默认提供者。
        /// </summary>
        /// <param name="contractId">契约标识。</param>
        /// <param name="operationId">操作标识。</param>
        /// <param name="pluginId">指定插件标识，空值表示清除。</param>
        /// <param name="cancellationToken">提交前的取消信号。</param>
        /// <returns>偏好保存任务。</returns>
        Task SetDefaultProviderAsync(string contractId, string operationId, string? pluginId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// 首页插件网格的显示列数。
        /// </summary>
        int PluginColumns { get; }

        /// <summary>
        /// 持久保存首页列表的显示偏好。
        /// </summary>
        /// <param name="columns">每行列数。</param>
        /// <param name="cancellationToken">提交前的取消信号。</param>
        /// <returns>偏好保存任务。</returns>
        Task SetPluginColumnsAsync(int columns, CancellationToken cancellationToken = default);

        /// <summary>
        /// 受理停用后立即拒绝新请求，等待在途操作结束并释放插件资源。
        /// </summary>
        /// <param name="pluginId">插件稳定标识。</param>
        /// <param name="cancellationToken">受理前取消停用请求，受理后仅取消本次等待。</param>
        /// <returns>事件回调内在受理后完成，其他调用在共享收尾结束后完成。</returns>
        Task DisablePluginAsync(string pluginId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 宿主退出前停止所有插件，失败时允许重试。
        /// </summary>
        /// <param name="cancellationToken">受理前取消退出请求，受理后仅取消本次等待。</param>
        /// <returns>所有插件的收尾任务。</returns>
        Task StopAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取所有模组信息
        /// </summary>
        /// <returns>返回获取到的所有模组信息</returns>
        IEnumerable<PluginDetails> GetAllPlugins();
    }
}
