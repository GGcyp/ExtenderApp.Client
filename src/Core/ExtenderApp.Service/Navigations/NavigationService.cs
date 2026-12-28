using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using Microsoft.Extensions.Logging;

namespace ExtenderApp.Services;

/// <summary>
/// 在界面线程协调插件页面切换和独立释放。
/// </summary>
internal sealed class NavigationService : INavigationService
{
    /// <summary>
    /// 持有插件运行实例的宿主服务。
    /// </summary>
    private readonly PluginService _plugins;

    /// <summary>
    /// 由宿主界面层识别启动页面。
    /// </summary>
    private readonly IPluginViewResolver _resolver;

    /// <summary>
    /// 用于将停用或退出时的页面清理切回界面线程。
    /// </summary>
    private readonly IDispatcherService _dispatcher;

    /// <summary>
    /// 当前页面所属插件的稳定标识。
    /// </summary>
    private string? _pluginId;

    /// <summary>
    /// 由返回首页、停用和退出共同等待的页面关闭任务。
    /// </summary>
    private Task? _closing;

    /// <summary>
    /// 当前页面的模型是否已经成功释放，重试视图清理时不再释放模型。
    /// </summary>
    private bool _modelReleased;

    /// <inheritdoc/>
    public event EventHandler? CurrentViewChanged;

    /// <inheritdoc/>
    public IView? CurrentView { get; private set; }

    /// <summary>
    /// 使用宿主的插件服务和界面调度器创建导航服务。
    /// </summary>
    /// <param name="plugins">插件服务。</param>
    /// <param name="dispatcher">界面调度器。</param>
    /// <param name="resolver">宿主页面入口解析器。</param>
    public NavigationService(PluginService plugins, IDispatcherService dispatcher, IPluginViewResolver resolver)
    {
        _plugins = plugins;
        _dispatcher = dispatcher;
        _resolver = resolver;
    }

    /// <summary>
    /// 在旧页面完全关闭后解析新页面，重复打开当前页面时直接复用。
    /// </summary>
    /// <param name="pluginId">插件稳定标识。</param>
    /// <returns>已显示插件页面时返回真，页面回调需要等待自身结束才能切换时返回假。</returns>
    public async Task<bool> NavigateToPluginAsync(string pluginId)
    {
        await _dispatcher.SwitchToMainThreadAsync();
        var runtime = _plugins.BeginPageOperation(pluginId, out var token);
        try
        {
            while (CurrentView is { } current)
            {
                if (_closing == null && !_modelReleased && _pluginId == pluginId)
                    return _plugins.TryPublishPage(runtime, null);
                if (PluginEventBus.IsPageCallback())
                    return false;
                await (_closing ??= PluginEventBus.RunDetachedAsync(() => ReleasePageAsync(current)));
                token.ThrowIfCancellationRequested();
            }

            IView? view;
            _plugins.Events.BeginPage(runtime);
            try
            {
                view = runtime.CreateStartupView(_resolver);
            }
            catch (Exception error)
            {
                try
                {
                    await _plugins.Events.EndPageAsync();
                }
                finally
                {
                    await ReleaseFailedCreationAsync(error);
                }
                throw;
            }
            if (view == null)
            {
                await _plugins.Events.EndPageAsync();
                return false;
            }

            if (!_plugins.TryPublishPage(runtime, () =>
                {
                    _pluginId = pluginId;
                    CurrentView = view;
                }))
            {
                try
                {
                    await _plugins.Events.EndPageAsync();
                }
                finally
                {
                    await ReleaseCandidateAsync(view, view.GetViewModel());
                }
                return false;
            }
            try
            {
                CurrentViewChanged?.Invoke(this, EventArgs.Empty);
                return true;
            }
            catch
            {
                await ClosePageAsync(pluginId);
                throw;
            }
        }
        finally
        {
            runtime.LeaveOperation();
        }
    }

    /// <summary>
    /// 关闭与请求匹配的页面，事件回调内部仅等待关闭请求受理。
    /// </summary>
    /// <param name="pluginId">目标插件，省略时关闭当前页面。</param>
    /// <returns>事件回调内表示请求已受理，其他调用方等待页面释放完成。</returns>
    public async Task ClosePageAsync(string? pluginId = null)
    {
        await _dispatcher.SwitchToMainThreadAsync();
        if (CurrentView is not { } view || (pluginId != null && _pluginId != pluginId))
            return;
        bool fromCallback = PluginEventBus.IsDelivering();
        if (_closing == null)
        {
            _closing = PluginEventBus.RunDetachedAsync(() => ReleasePageAsync(view));
            if (fromCallback)
                _ = ObservePageCloseAsync(_closing, _pluginId!);
        }
        if (!fromCallback)
            await _closing;
    }

    /// <summary>
    /// 记录事件回调发起的延后关闭失败，保留共享任务的原始完成状态。
    /// </summary>
    /// <param name="closing">本次页面的共享关闭任务。</param>
    /// <param name="pluginId">发起关闭时的页面所属插件标识。</param>
    /// <returns>关闭结果处理完成的任务。</returns>
    private async Task ObservePageCloseAsync(Task closing, string pluginId)
    {
        try
        {
            await closing;
        }
        catch (OperationCanceledException) when (closing.IsCanceled)
        {
            return;
        }
        catch (Exception error)
        {
            _plugins.Logger.LogError(error, "事件回调请求关闭插件 {PluginId} 的页面后，页面清理失败。", pluginId);
        }
    }

    /// <summary>
    /// 等待页面模型停止接收回调后解除导航引用，不释放插件级服务。
    /// </summary>
    /// <param name="view">当前页面。</param>
    /// <returns>页面清理完成后结束的任务。</returns>
    private async Task ReleasePageAsync(IView view)
    {
        // 先停止接收新通知，再发布共享关闭任务，避免同步完成或回调重入时重复清理。
        var callbacks = _plugins.Events.EndPageAsync();
        await Task.Yield();
        object? releasing = null;
        try
        {
            await callbacks;
            if (!_modelReleased)
            {
                releasing = view.GetViewModel();
                await ReleaseResourceAsync(releasing);
                _modelReleased = true;
            }
            releasing = view;
            await ReleaseResourceAsync(view);
            releasing = null;

            CurrentView = null;
            _pluginId = null;
            _modelReleased = false;
            CurrentViewChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            // 已标记释放的对象不会再次执行清理，保留首次失败，防止误报成功。
            if (releasing is not DisposableObject { IsDisposed: true })
                _closing = null;
        }
    }

    /// <summary>
    /// 沿容器异常链取回尚未交付的实例，并解除异常对页面的引用。
    /// </summary>
    /// <param name="error">页面创建或注入异常。</param>
    /// <returns>清理完成的任务。</returns>
    private static async ValueTask ReleaseFailedCreationAsync(Exception error)
    {
        IView? view = null;
        IViewModel? model = null;
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            if (current.Data[typeof(IView)] is IView failedView)
            {
                view = failedView;
                current.Data.Remove(typeof(IView));
            }
            if (current.Data[typeof(IViewModel)] is IViewModel failedModel)
            {
                model = failedModel;
                current.Data.Remove(typeof(IViewModel));
            }
        }
        try
        {
            await ReleaseCandidateAsync(view, model);
        }
        catch (Exception cleanupError)
        {
            throw new AggregateException("插件页面创建和清理均失败。", error, cleanupError);
        }
    }

    /// <summary>
    /// 释放未交付的资源，模型清理失败时仍尝试释放视图。
    /// </summary>
    /// <param name="view">已创建的候选视图。</param>
    /// <param name="model">已创建的页面模型。</param>
    /// <returns>候选资源的清理任务。</returns>
    private static async ValueTask ReleaseCandidateAsync(IView? view, object? model)
    {
        try
        {
            await ReleaseResourceAsync(model);
        }
        finally
        {
            await ReleaseResourceAsync(view);
        }
    }

    /// <summary>
    /// 优先异步释放单个页面资源。
    /// </summary>
    /// <param name="resource">视图或页面模型。</param>
    /// <returns>资源释放任务。</returns>
    private static ValueTask ReleaseResourceAsync(object? resource)
    {
        if (resource is IAsyncDisposable asyncResource)
            return asyncResource.DisposeAsync();
        if (resource is IDisposable disposable)
            disposable.Dispose();
        return ValueTask.CompletedTask;
    }
}
