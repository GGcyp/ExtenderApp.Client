using ExtenderApp.Contracts;

namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 为调用方提供逐次匹配和授权的强类型代理。
/// </summary>
public interface ICapabilityService
{
    /// <summary>
    /// 获取调用时自动选择提供者的代理。
    /// </summary>
    /// <typeparam name="T">公开业务契约。</typeparam>
    /// <returns>未绑定运行实例的代理。</returns>
    T Get<T>() where T : class;

    /// <summary>
    /// 获取定向调用代理。
    /// </summary>
    /// <typeparam name="T">公开业务契约。</typeparam>
    /// <param name="pluginId">提供者的稳定标识。</param>
    /// <returns>指定提供者的代理。</returns>
    T Get<T>(string pluginId) where T : class;
}

/// <summary>
/// 供业务契约程序集登记生成的代理入口及操作声明。
/// </summary>
public interface IPluginBindingRegistry
{
    /// <summary>
    /// 登记一个公开业务契约。
    /// </summary>
    /// <typeparam name="TContract">公开接口。</typeparam>
    /// <param name="create">生成的代理创建入口。</param>
    /// <param name="operations">接口声明的操作。</param>
    void Register<TContract>(Func<ICapabilityDispatcher, string?, TContract> create,
        params PluginCapabilityInfo[] operations) where TContract : class;
}

/// <summary>
/// 供生成的代理向宿主提交一次强类型调用。
/// </summary>
public interface ICapabilityDispatcher
{
    /// <summary>
    /// 在目标插件运行期间授权并执行指定操作。
    /// </summary>
    /// <typeparam name="TContract">公开接口。</typeparam>
    /// <typeparam name="TResult">契约声明的结果结构。</typeparam>
    /// <param name="pluginId">指定提供者，空值表示自动选择。</param>
    /// <param name="operation">公开操作声明。</param>
    /// <param name="resource">从当前实参读取映射资源。</param>
    /// <param name="invoke">强类型业务调用。</param>
    /// <param name="failure">从消息、异常和错误码创建失败结果。</param>
    /// <param name="cancellationToken">请求取消令牌。</param>
    /// <returns>业务结果或调度错误。</returns>
    ValueTask<TResult> InvokeAsync<TContract, TResult>(string? pluginId, PluginCapabilityInfo operation,
        Func<PluginResourceInfo, object?> resource, Func<TContract, CancellationToken, ValueTask<TResult>> invoke,
        Func<string, Exception?, string, TResult> failure, CancellationToken cancellationToken)
        where TContract : class where TResult : struct;
}
