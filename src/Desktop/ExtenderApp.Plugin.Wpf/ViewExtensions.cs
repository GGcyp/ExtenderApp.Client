using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Plugin.Contracts.Views
{
    /// <summary>
    /// 为视图与视图模型注册提供扩展方法。
    /// </summary>
    public static class ViewExtensions
    {
        /// <summary>
        /// 创建视图并注入对应视图模型，失败时交还未交付的页面资源。
        /// </summary>
        /// <typeparam name="TView">具体视图类型。</typeparam>
        /// <typeparam name="TViewModel">对应的视图模型类型。</typeparam>
        /// <param name="provider">当前作用域的服务提供者。</param>
        /// <returns>已完成注入的视图实例。</returns>
        private static TView CreateView<TView, TViewModel>(IServiceProvider provider)
            where TView : class, IView
            where TViewModel : class, IViewModel
        {
            var view = ActivatorUtilities.CreateInstance<TView>(provider);
            TViewModel? model = null;
            try
            {
                model = provider.GetRequiredService<TViewModel>();
                view.Inject(model);
                return view;
            }
            catch (Exception error)
            {
                if (provider.GetService<IPluginContext>() != null)
                {
                    // 插件页面由宿主在异步解析边界清理，保留模型工厂自身失败时附带的实例。
                    error.Data[typeof(IView)] = view;
                    if (model != null)
                        error.Data[typeof(IViewModel)] = model;
                }
                else if (view is IDisposable disposable)
                {
                    // 宿主容器已接收成功解析的模型，工厂只清理尚未返回的视图。
                    disposable.Dispose();
                }
                throw;
            }
        }

        /// <summary>
        /// 将指定的视图类型 <typeparamref name="TView"/> 与视图模型类型 <typeparamref name="TViewModel"/> 一起注册为瞬态（Transient）。在解析视图实例时会自动从容器解析对应的视图模型并注入到视图中。
        /// </summary>
        /// <typeparam name="TView">要注册的视图类型，必须实现 <see cref="IView"/>。</typeparam>
        /// <typeparam name="TViewModel">要注册的视图模型类型，必须实现 <see cref="IViewModel"/>。</typeparam>
        /// <param name="services">要添加注册的 <see cref="IServiceCollection"/> 实例。</param>
        /// <returns>返回传入的 <see cref="IServiceCollection"/> 以便链式调用。</returns>
        /// <exception cref="ArgumentNullException">当 <paramref name="services"/> 为 <c>null</c> 时抛出。</exception>
        public static IServiceCollection AddView<TView, TViewModel>(this IServiceCollection services)
            where TView : class, IView
            where TViewModel : class, IViewModel
        {
            ArgumentNullException.ThrowIfNull(services);

            services.AddTransient<TView>(CreateView<TView, TViewModel>);
            return services;
        }

        /// <summary>
        /// 将视图接口 <typeparamref name="TIView"/>、具体视图实现 <typeparamref name="TView"/> 与视图模型类型 <typeparamref name="TViewModel"/>
        /// 注册为瞬态。按接口或具体类型解析时分别创建已注入的视图，避免容器重复跟踪同一实例。
        /// </summary>
        /// <typeparam name="TIView">视图接口类型，必须实现 <see cref="IView"/>。</typeparam>
        /// <typeparam name="TView">具体视图实现类型，应继承或实现 <typeparamref name="TIView"/>。</typeparam>
        /// <typeparam name="TViewModel">视图模型类型，必须实现 <see cref="IViewModel"/>。</typeparam>
        /// <param name="services">要添加注册的 <see cref="IServiceCollection"/> 实例。</param>
        /// <returns>返回传入的 <see cref="IServiceCollection"/> 以便链式调用。</returns>
        /// <exception cref="ArgumentNullException">当 <paramref name="services"/> 为 <c>null</c> 时抛出。</exception>
        public static IServiceCollection AddView<TIView, TView, TViewModel>(this IServiceCollection services)
            where TIView : class, IView
            where TView : class, TIView
            where TViewModel : class, IViewModel
        {
            ArgumentNullException.ThrowIfNull(services);

            services.AddTransient<TView>(CreateView<TView, TViewModel>);
            services.AddTransient<TIView>(CreateView<TView, TViewModel>);
            return services;
        }
    }
}
