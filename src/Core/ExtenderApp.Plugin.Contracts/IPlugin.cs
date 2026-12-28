using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 定义插件的服务注册入口。
/// </summary>
public interface IPlugin
{
    /// <summary>
    /// 注册插件提供的服务。
    /// </summary>
    /// <param name="services">用于注册插件服务的服务集合。</param>
    void AddService(IServiceCollection services);
}
