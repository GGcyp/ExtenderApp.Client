using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Contracts;

namespace ExtenderApp.Abstract;

/// <summary>
/// 协调宿主就绪和可取消的退出请求。
/// </summary>
public interface IHostLifecycleService
{
    /// <summary>
    /// 当前宿主状态。
    /// </summary>
    HostState State { get; }

    /// <summary>
    /// 初始化必要服务并等待首页首次呈现。
    /// </summary>
    /// <param name="cancellationToken">启动取消令牌。</param>
    /// <returns>仅首次启动成功时交给桌面入口的用户能力服务。</returns>
    Task<ICapabilityService> StartAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 合并并发退出请求，等待退出决策和插件收尾。
    /// </summary>
    /// <returns>完成停止返回真，返回应用时为假。</returns>
    Task<bool> RequestExitAsync();
}
