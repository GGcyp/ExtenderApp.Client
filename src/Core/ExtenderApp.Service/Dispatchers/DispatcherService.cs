using ExtenderApp.Abstract;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Contracts;
using Microsoft.Extensions.Logging;

namespace ExtenderApp.Services
{
    /// <summary>
    /// 使用宿主启动时捕获的同步上下文调度界面操作。
    /// </summary>
    internal class DispatcherService : IDispatcherService
    {
        /// <summary>
        /// 记录线程切换时无法直接返回给等待方的投递异常。
        /// </summary>
        private readonly ILogger<IDispatcherService> _logger;

        /// <summary>
        /// 宿主启动线程及其同步上下文。
        /// </summary>
        private readonly IMainThreadContext _mainThreadContext;

        /// <summary>
        /// 使用宿主注册的界面线程上下文初始化调度器。
        /// </summary>
        /// <param name="logger">调度日志。</param>
        /// <param name="mainThreadContext">宿主启动线程上下文。</param>
        public DispatcherService(ILogger<IDispatcherService> logger, IMainThreadContext mainThreadContext)
        {
            _logger = logger;
            _mainThreadContext = mainThreadContext;
        }

        #region 同步调度

        /// <summary>
        /// 在界面线程同步执行操作。
        /// </summary>
        /// <param name="action">界面操作。</param>
        public void Invoke(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            if (CheckAccess())
                action();
            else
                GetContext().Send(static state => ((Action)state!).Invoke(), action);
        }

        /// <summary>
        /// 在界面线程同步执行带参数的操作。
        /// </summary>
        /// <typeparam name="T">参数类型。</typeparam>
        /// <param name="action">界面操作。</param>
        /// <param name="send">传给操作的参数。</param>
        public void Invoke<T>(Action<T> action, T send)
        {
            ArgumentNullException.ThrowIfNull(action);
            Invoke(_ => action(send), null);
        }

        /// <summary>
        /// 仅当调用方已经位于界面线程时直接执行，否则同步发送到界面线程。
        /// </summary>
        /// <param name="callback">界面回调。</param>
        /// <param name="obj">回调状态。</param>
        public void Invoke(SendOrPostCallback callback, object? obj)
        {
            ArgumentNullException.ThrowIfNull(callback);
            if (CheckAccess())
                callback(obj);
            else
                GetContext().Send(callback, obj);
        }

        #endregion

        #region 异步调度

        /// <summary>
        /// 将操作提交到界面队列，投递失败时向调用方抛出异常。
        /// </summary>
        /// <param name="action">界面操作。</param>
        public void InvokeAsync(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            GetContext().Post(static state => ((Action)state!).Invoke(), action);
        }

        /// <summary>
        /// 将带参数的操作提交到界面队列。
        /// </summary>
        /// <typeparam name="T">参数类型。</typeparam>
        /// <param name="action">界面操作。</param>
        /// <param name="send">传给操作的参数。</param>
        public void InvokeAsync<T>(Action<T> action, T send)
        {
            ArgumentNullException.ThrowIfNull(action);
            InvokeAsync(_ => action(send), null);
        }

        /// <summary>
        /// 异步提交界面回调，投递失败时向调用方抛出异常。
        /// </summary>
        /// <param name="callback">界面回调。</param>
        /// <param name="obj">回调状态。</param>
        public void InvokeAsync(SendOrPostCallback callback, object? obj)
        {
            ArgumentNullException.ThrowIfNull(callback);
            GetContext().Post(callback, obj);
        }

        /// <summary>
        /// 等待界面操作完成并通过任务传递投递异常和操作异常。
        /// </summary>
        /// <typeparam name="TResult">结果类型。</typeparam>
        /// <param name="callback">界面操作。</param>
        /// <returns>界面操作的完成任务。</returns>
        public async Task<TResult?> InvokeAsync<TResult>(Func<TResult> callback)
        {
            if (callback == null)
                return default;
            if (CheckAccess())
                return callback();

            var completion = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            GetContext().Post(_ =>
            {
                try
                {
                    if (!CheckAccess())
                        throw new InvalidOperationException("同步上下文未切换到界面线程。");
                    completion.SetResult(callback());
                }
                catch (OperationCanceledException ex)
                {
                    completion.SetCanceled(ex.CancellationToken);
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }, null);
            return await completion.Task.ConfigureAwait(false);
        }

        #endregion

        #region 线程切换

        /// <summary>
        /// 判断当前线程是否为宿主启动时捕获的界面线程。
        /// </summary>
        /// <returns>位于界面线程时返回真。</returns>
        public bool CheckAccess()
        {
            return Thread.CurrentThread == _mainThreadContext.MainThread;
        }

        /// <summary>
        /// 获取可用于跨线程调度的界面上下文。
        /// </summary>
        /// <returns>界面同步上下文。</returns>
        private SynchronizationContext GetContext()
        {
            if (_mainThreadContext.MainThread is not { IsAlive: true } || _mainThreadContext.Context is not { } context)
                throw new InvalidOperationException("界面线程或同步上下文不可用。");
            return context;
        }

        /// <summary>
        /// 切换到界面线程，投递失败时通过等待器的取消通道结束等待。
        /// </summary>
        /// <param name="token">调用方取消令牌。</param>
        /// <returns>界面线程切换等待对象。</returns>
        public ThreadSwitchAwaitable SwitchToMainThreadAsync(CancellationToken token = default)
        {
            if (CheckAccess() || token.IsCancellationRequested)
                return new ThreadSwitchAwaitable(null, null, true, token);

            return ScheduleSwitch(GetContext(), token);
        }

        /// <summary>
        /// 在跨线程投递失败时仅恢复取消状态的等待器，阻止后续界面逻辑执行。
        /// </summary>
        /// <param name="context">界面同步上下文。</param>
        /// <param name="token">调用方取消令牌。</param>
        /// <returns>可通过取消结束的线程切换等待对象。</returns>
        private ThreadSwitchAwaitable ScheduleSwitch(SynchronizationContext context, CancellationToken token)
        {
            var cancellation = new CancellationTokenSource();
            return new ThreadSwitchAwaitable(continuation =>
            {
                if (token.IsCancellationRequested)
                {
                    cancellation.Cancel();
                    cancellation.Dispose();
                    continuation();
                    return;
                }
                try
                {
                    context.Post(_ =>
                    {
                        if (token.IsCancellationRequested || !CheckAccess())
                            cancellation.Cancel();
                        cancellation.Dispose();
                        continuation();
                    }, null);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "切换到界面线程失败。");
                    cancellation.Cancel();
                    cancellation.Dispose();
                    continuation();
                }
            }, null, false, cancellation.Token);
        }

        /// <summary>
        /// 从界面线程切换到线程池。
        /// </summary>
        /// <param name="token">调用方取消令牌。</param>
        /// <returns>后台线程切换等待对象。</returns>
        public ThreadSwitchAwaitable SwitchToBackgroundThreadAsync(CancellationToken token = default)
        {
            return new ThreadSwitchAwaitable(InvokeBackgroundThread, null, !CheckAccess(), token);
        }

        /// <summary>
        /// 将指定操作排入线程池在后台线程执行。
        /// </summary>
        /// <param name="action">要执行的操作。</param>
        private static void InvokeBackgroundThread(Action action)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static state => ((Action)state!)(), action);
        }

        #endregion
    }
}
