using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Plugin.Contracts
{
    /// <summary>
    /// 为 ViewModel 注册提供扩展方法的静态类。
    /// </summary>
    public static class ViewModelExtensions
    {
        /// <summary>
        /// 创建并注入视图模型，失败时交还尚未被容器接收的实例。
        /// </summary>
        /// <typeparam name="T">要创建的视图模型类型，必须实现 <see cref="IViewModel"/>。</typeparam>
        /// <param name="serviceProvider">用于解析依赖项的服务提供者。</param>
        /// <returns>已创建并注入服务提供者的视图模型实例。</returns>
        private static T CreateViewModel<T>(IServiceProvider serviceProvider) where T : class, IViewModel
        {
            var viewModel = ActivatorUtilities.CreateInstance<T>(serviceProvider);
            try
            {
                viewModel.Inject(serviceProvider);
                return viewModel;
            }
            catch (Exception error)
            {
                // 插件解析边界负责异步释放，不能在同步工厂中阻塞界面线程。
                if (serviceProvider.GetService<IPluginContext>() != null)
                    error.Data[typeof(IViewModel)] = viewModel;
                else if (viewModel is IDisposable disposable)
                    disposable.Dispose();
                throw;
            }
        }

        /// <summary>
        /// 将指定的视图模型类型注册到 <see cref="IServiceCollection"/> 中。
        /// 注册时使用工厂委托创建实例（通过 <see cref="CreateViewModel{T}"/>），
        /// 并允许指定生命周期（默认为 <see cref="ServiceLifetime.Transient"/>）。
        /// </summary>
        /// <typeparam name="TViewModel">要注册的视图模型类型，必须实现 <see cref="IViewModel"/>。</typeparam>
        /// <param name="services">要添加注册的 <see cref="IServiceCollection"/> 实例。</param>
        /// <param name="lifetime">注册生命周期，默认瞬态（Transient）。</param>
        /// <returns>返回传入的 <see cref="IServiceCollection"/> 以便链式调用。</returns>
        public static IServiceCollection AddViewModel<TViewModel>(this IServiceCollection services, ServiceLifetime lifetime = ServiceLifetime.Transient)
            where TViewModel : class, IViewModel
        {
            switch (lifetime)
            {
                case ServiceLifetime.Transient:
                    services.AddTransient(CreateViewModel<TViewModel>);
                    break;

                case ServiceLifetime.Scoped:
                    services.AddScoped(CreateViewModel<TViewModel>);
                    break;

                case ServiceLifetime.Singleton:
                    services.AddSingleton(CreateViewModel<TViewModel>);
                    break;
            }
            return services;
        }
    }
}
