using System.Linq.Expressions;
using System.Reflection;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using Microsoft.Extensions.Logging;

namespace ExtenderApp.Services;

/// <summary>
/// 维护当前运行插件的即时订阅及各订阅的投递顺序。
/// </summary>
/// <param name="host">协调退出并控制事件接收的插件服务。</param>
/// <param name="authorization">插件会话授权服务。</param>
/// <param name="dispatcher">宿主线程调度器。</param>
/// <param name="logger">事件处理错误日志。</param>
internal sealed class PluginEventBus(PluginService host, AuthorizationService authorization, IDispatcherService dispatcher,
    ILogger<PluginEventBus> logger)
{
    /// <summary>
    /// 宿主是否允许订阅和投递新事件。
    /// </summary>
    private bool AcceptingEvents => !host.IsShuttingDown;

    /// <summary>
    /// 当前有效或尚有投递未结束的订阅，兼作队列和页面归属的同步锁。
    /// </summary>
    private readonly List<Subscription> _subscriptions = new();

    /// <summary>
    /// 导航正在创建或展示的页面及其独立关闭信号。
    /// </summary>
    private (PluginRuntime Runtime, CancellationTokenSource Lifetime)? _page;

    /// <summary>
    /// 当前异步调用链上的回调，用于防止重入后等待自身。
    /// </summary>
    private static readonly AsyncLocal<Delivery?> Current = new();

    #region 入口和页面归属

    /// <summary>
    /// 为本次插件运行绑定独立身份，运行结束时解除剩余订阅。
    /// </summary>
    /// <param name="runtime">实际插件运行实例。</param>
    /// <param name="session">插件主动会话。</param>
    /// <returns>仅供本次运行使用的入口。</returns>
    internal IDesktopPluginEventBus Bind(PluginRuntime runtime,
        (string Id, CancellationToken Ended, CallerType Type, string CallerId) session)
    {
        session.Ended.Register(() =>
        {
            lock (_subscriptions)
                _subscriptions.RemoveAll(item =>
                {
                    if (item.Owner.SessionId != session.Id)
                        return false;
                    item.Removed = true;
                    // 同时关闭页面时仍须能等到正在执行的页面回调结束。
                    return item.Tail.IsCompleted;
                });
        });
        return new Endpoint(this, runtime, session.Id, session.Ended, default);
    }

    /// <summary>
    /// 在构造页面及模型之前开启本次页面订阅。
    /// </summary>
    /// <param name="runtime">页面所属插件。</param>
    internal void BeginPage(PluginRuntime runtime)
    {
        lock (_subscriptions)
        {
            if (_page != null)
                throw new InvalidOperationException("上一页面尚未完成事件清理。");
            _page = (runtime, new CancellationTokenSource());
        }
    }

    /// <summary>
    /// 先关闭页面入口，再取消并等待已入队的回调退出。
    /// </summary>
    /// <returns>页面订阅清理任务。</returns>
    internal async Task EndPageAsync()
    {
        CancellationTokenSource lifetime;
        Task pending;
        lock (_subscriptions)
        {
            if (_page is not { } page)
                return;
            _page = null;
            lifetime = page.Lifetime;
            pending = Task.WhenAll(_subscriptions.Where(s => s.Owner.Page == lifetime.Token).Select(s => s.Tail));
            _subscriptions.RemoveAll(s => s.Owner.Page == lifetime.Token);
        }
        using (lifetime)
            await Task.WhenAll(lifetime.CancelAsync(), pending);
    }

    /// <summary>
    /// 检查当前调用链是否仍处于事件投递中。
    /// </summary>
    /// <returns>当前调用链上存在未结束的事件回调时返回真。</returns>
    internal static bool IsDelivering()
    {
        for (var item = Current.Value; item != null; item = item.Parent)
            if (!item.Done.Task.IsCompleted)
                return true;
        return false;
    }

    /// <summary>
    /// 检查当前回调是否属于正在关闭的页面。
    /// </summary>
    /// <returns>当前调用链上是否存在页面回调。</returns>
    internal static bool IsPageCallback()
    {
        for (var item = Current.Value; item != null; item = item.Parent)
            if (!item.Done.Task.IsCompleted && item.Target.Owner.Page.CanBeCanceled)
                return true;
        return false;
    }

    /// <summary>
    /// 启动独立的收尾流程，避免收尾任务继承发起请求的事件回调身份。
    /// </summary>
    /// <param name="execute">页面关闭或插件停止入口。</param>
    /// <returns>原始共享收尾任务。</returns>
    internal static Task RunDetachedAsync(Func<Task> execute)
    {
        var previous = Current.Value;
        Current.Value = null;
        try
        {
            return execute();
        }
        finally
        {
            Current.Value = previous;
        }
    }

    /// <summary>
    /// 固定运行会话及可选的页面归属，不接受调用者指定身份。
    /// </summary>
    /// <param name="bus">宿主事件总线。</param>
    /// <param name="runtime">所属插件。</param>
    /// <param name="sessionId">当前会话标识。</param>
    /// <param name="ended">插件结束信号。</param>
    /// <param name="page">页面结束信号，插件入口不使用。</param>
    private sealed class Endpoint(PluginEventBus bus, PluginRuntime runtime, string sessionId,
        CancellationToken ended, CancellationToken page) : IDesktopPluginEventBus
    {
        internal PluginRuntime Runtime { get; } = runtime;
        internal string PluginId => Runtime.Details.Id!;
        internal string SessionId { get; } = sessionId;
        internal CancellationToken Ended { get; } = ended;
        internal CancellationToken Page { get; } = page;

        /// <summary>
        /// 绑定当前页面，禁止旧页面入口转到新页面。
        /// </summary>
        /// <returns>页面订阅入口。</returns>
        public IDesktopPluginEventBus ForPage()
        {
            lock (bus._subscriptions)
            {
                Ended.ThrowIfCancellationRequested();
                Page.ThrowIfCancellationRequested();
                if (bus._page is not { } current || current.Runtime != Runtime)
                    throw new InvalidOperationException("该插件当前没有活动页面。");
                return Page.CanBeCanceled ? this : new Endpoint(bus, Runtime, SessionId, Ended, current.Lifetime.Token);
            }
        }

        /// <summary>
        /// 按公共契约在发布线程接收通知。
        /// </summary>
        /// <typeparam name="TEvent">事件类型。</typeparam>
        /// <param name="handler">事件处理方法。</param>
        /// <returns>取消当前订阅的凭据。</returns>
        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler) where TEvent : notnull =>
            Subscribe(handler, PluginEventThread.PublisherThread);

        /// <summary>
        /// 以本次插件会话检查订阅权限。
        /// </summary>
        /// <typeparam name="TEvent">事件类型。</typeparam>
        /// <param name="handler">事件处理方法。</param>
        /// <param name="thread">执行线程。</param>
        /// <returns>提前解除订阅的凭据。</returns>
        public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, ValueTask> handler,
            PluginEventThread thread) where TEvent : notnull
        {
            ArgumentNullException.ThrowIfNull(handler);
            if (!Enum.IsDefined(thread))
                throw new ArgumentOutOfRangeException(nameof(thread));
            return bus.Subscribe(this, handler, thread);
        }

        /// <summary>
        /// 从当前运行实例发布强类型通知。
        /// </summary>
        /// <typeparam name="TEvent">事件类型。</typeparam>
        /// <param name="notification">本次事件数据。</param>
        /// <param name="cancellationToken">发布取消信号。</param>
        /// <returns>所有回调的完成任务。</returns>
        public async ValueTask PublishAsync<TEvent>(TEvent notification, CancellationToken cancellationToken = default)
            where TEvent : notnull
        {
            ArgumentNullException.ThrowIfNull(notification);
            cancellationToken.ThrowIfCancellationRequested();
            Ended.ThrowIfCancellationRequested();
            Page.ThrowIfCancellationRequested();
            if (notification.GetType() != typeof(TEvent) || !typeof(TEvent).IsDefined(typeof(PluginEventAttribute), false))
                throw new ArgumentException("必须按实际声明的事件类型发布。", nameof(notification));

            Runtime.EnterOperation();
            try
            {
                using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(Ended, Page, cancellationToken);
                await bus.PublishAsync(this, notification, lifetime.Token);
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                Runtime.LeaveOperation();
            }
        }
    }

    #endregion

    #region 权限校验

    /// <summary>
    /// 读取公开声明，绑定实际资源属性并核对订阅者的已有权限。
    /// </summary>
    /// <typeparam name="TEvent">事件类型。</typeparam>
    /// <param name="owner">订阅入口。</param>
    /// <param name="handler">处理方法。</param>
    /// <param name="thread">调度方式。</param>
    /// <returns>订阅凭据。</returns>
    private IDisposable Subscribe<TEvent>(Endpoint owner, Func<TEvent, CancellationToken, ValueTask> handler,
        PluginEventThread thread) where TEvent : notnull
    {
        owner.Ended.ThrowIfCancellationRequested();
        var type = typeof(TEvent);
        var declaration = type.GetCustomAttribute<PluginEventAttribute>();
        var mappings = type.GetCustomAttributes<PluginResourceAttribute>().ToArray();
        if (!type.IsVisible || declaration == null || string.IsNullOrWhiteSpace(declaration.Id) ||
            declaration.Permissions is not { Length: > 0 } ||
            declaration.Permissions.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("事件标识、权限或资源声明不完整。");

        var permissions = declaration.Permissions.Where(p => !mappings.Any(m => m.Permission == p)).ToArray();
        if (permissions.Any(p => AuthorizationPolicy.RequiredPermission(p) != null))
            throw new InvalidOperationException($"事件 {declaration.Id} 缺少必要的资源映射。");
        var readers = new Func<TEvent, object?>[mappings.Length];
        for (int i = 0; i < mappings.Length; i++)
        {
            var mapping = mappings[i];
            var property = type.GetProperty(mapping.PropertyName ?? "", BindingFlags.Public | BindingFlags.Instance);
            if (property?.GetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0 ||
                !AuthorizationPolicy.Matches(mapping.Permission, mapping.ResourceType.ToString()))
                throw new InvalidOperationException($"事件 {declaration.Id} 的资源映射无效。");
            var parameter = Expression.Parameter(type);
            readers[i] = Expression.Lambda<Func<TEvent, object?>>(
                Expression.Convert(Expression.Property(parameter, property), typeof(object)), parameter).Compile();
        }

        var subscription = new Subscription<TEvent>(this, owner, declaration.Id, thread, handler, permissions, mappings, readers);
        lock (_subscriptions)
        {
            if (!AcceptingEvents)
                throw new OperationCanceledException("宿主正在退出。");
            owner.Ended.ThrowIfCancellationRequested();
            if (owner.Page.CanBeCanceled && (_page is not { } page || page.Lifetime.Token != owner.Page))
                throw new OperationCanceledException("页面已关闭。");
            if (!authorization.AuthorizeEvent(owner.Runtime, owner.SessionId, permissions, mappings))
                throw new UnauthorizedAccessException($"订阅事件 {declaration.Id} 缺少同一发布者的完整授权。");
            _subscriptions.Add(subscription);
        }
        return subscription;
    }

    #endregion

    #region 投递与清理

    /// <summary>
    /// 保存单个订阅的排队末尾，主动解除时仍保留在途任务供页面关闭等待。
    /// </summary>
    /// <param name="bus">宿主事件总线。</param>
    /// <param name="owner">订阅入口。</param>
    /// <param name="eventId">事件标识。</param>
    /// <param name="thread">执行线程。</param>
    private abstract class Subscription(PluginEventBus bus, Endpoint owner, string eventId, PluginEventThread thread)
        : IDisposable
    {
        internal Endpoint Owner { get; } = owner;
        internal string EventId { get; } = eventId;
        internal PluginEventThread Thread { get; } = thread;
        internal Task Tail { get; set; } = Task.CompletedTask;

        /// <summary>
        /// 当前回调嵌套发布且尚未结束的投递，仅在持有订阅锁时访问。
        /// </summary>
        internal List<Delivery>? Pending { get; set; }

        /// <summary>
        /// 订阅已主动解除，排队投递无需再调度。
        /// </summary>
        internal volatile bool Removed;

        /// <summary>
        /// 检查当前订阅是否直接或间接等待指定订阅。
        /// </summary>
        /// <param name="source">本次嵌套发布的来源。</param>
        /// <param name="visited">本次检查已经遍历的订阅。</param>
        /// <returns>追加投递会造成循环等待时返回真。</returns>
        internal bool WaitsFor(Subscription source, HashSet<Subscription>? visited = null)
        {
            if (this == source)
                return true;
            if (Pending == null)
                return false;
            visited ??= new HashSet<Subscription>();
            if (!visited.Add(this))
                return false;
            foreach (var child in Pending)
                if (child.Target.WaitsFor(source, visited))
                    return true;
            return false;
        }

        /// <summary>
        /// 停止后续投递，不在处理方法内同步等待自己。
        /// </summary>
        public void Dispose()
        {
            lock (bus._subscriptions)
            {
                Removed = true;
                if (Tail.IsCompleted)
                    bus._subscriptions.Remove(this);
            }
        }
    }

    /// <summary>
    /// 为订阅绑定强类型处理方法及公开的资源读取委托。
    /// </summary>
    /// <typeparam name="TEvent">事件类型。</typeparam>
    /// <param name="bus">宿主事件总线。</param>
    /// <param name="owner">订阅入口。</param>
    /// <param name="eventId">事件标识。</param>
    /// <param name="thread">执行线程。</param>
    /// <param name="handler">处理方法。</param>
    /// <param name="permissions">独立于资源映射的纯操作权限。</param>
    /// <param name="mappings">资源声明。</param>
    /// <param name="readers">实际值读取方法。</param>
    private sealed class Subscription<TEvent>(PluginEventBus bus, Endpoint owner, string eventId, PluginEventThread thread,
        Func<TEvent, CancellationToken, ValueTask> handler, string[] permissions,
        PluginResourceAttribute[] mappings, Func<TEvent, object?>[] readers)
        : Subscription(bus, owner, eventId, thread) where TEvent : notnull
    {
        internal Func<TEvent, CancellationToken, ValueTask> Handler { get; } = handler;

        /// <summary>
        /// 在锁外读取资源，随后统一核对订阅、页面、授权和插件状态并登记回调开始。
        /// </summary>
        /// <param name="authorization">当前宿主的授权服务。</param>
        /// <param name="publisher">发布插件标识。</param>
        /// <param name="notification">本次通知。</param>
        /// <param name="token">投递取消信号。</param>
        /// <returns>是否允许执行处理方法。</returns>
        internal bool TryBegin(AuthorizationService authorization, string publisher, TEvent notification, CancellationToken token)
        {
            var resources = mappings.Length == 0 ? Array.Empty<string>() : new string[mappings.Length];
            for (int i = 0; i < mappings.Length; i++)
            {
                var mapping = mappings[i];
                var value = AuthorizationPolicy.ReadResource(mapping.ResourceType, readers[i](notification), publisher);
                if (value == null)
                    return false;
                resources[i] = value;
            }
            lock (bus._subscriptions)
            {
                if (!bus.AcceptingEvents || Removed || token.IsCancellationRequested ||
                    Owner.Page.CanBeCanceled && (bus._page is not { } page || page.Lifetime.Token != Owner.Page))
                    return false;
                return authorization.AuthorizeEvent(Owner.Runtime, Owner.SessionId, permissions, mappings, publisher, resources);
            }
        }
    }

    /// <summary>
    /// 一次投递只等待同一订阅的前序任务，其他订阅独立调度。
    /// </summary>
    /// <param name="target">目标订阅。</param>
    /// <param name="publisher">发布插件入口。</param>
    /// <param name="previous">同订阅的前序投递。</param>
    /// <param name="parent">触发本次发布的回调。</param>
    private sealed class Delivery(Subscription target, Endpoint publisher, Task previous, Delivery? parent)
    {
        internal Subscription Target { get; } = target;
        internal Endpoint Publisher { get; } = publisher;
        internal Task Previous { get; } = previous;
        internal Delivery? Parent { get; } = parent;
        internal TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>
    /// 在同一临界区确定各订阅的先后顺序，随后离开锁执行通知。
    /// </summary>
    /// <typeparam name="TEvent">事件类型。</typeparam>
    /// <param name="publisher">发布入口。</param>
    /// <param name="notification">事件数据。</param>
    /// <param name="token">本次发布取消信号。</param>
    /// <returns>本轮投递完成任务。</returns>
    private Task PublishAsync<TEvent>(Endpoint publisher, TEvent notification, CancellationToken token)
        where TEvent : notnull
    {
        List<Delivery>? deliveries = null;
        int cycles = 0;
        var parent = Current.Value;
        lock (_subscriptions)
        {
            if (!AcceptingEvents)
                throw new OperationCanceledException("宿主正在退出。");
            while (parent != null && parent.Done.Task.IsCompleted)
                parent = parent.Parent;
            foreach (var item in _subscriptions)
            {
                if (item is not Subscription<TEvent> || item.Removed || !item.Owner.Runtime.IsRunning ||
                    item.Owner.Ended.IsCancellationRequested)
                    continue;
                if (parent != null)
                {
                    var ancestor = parent;
                    while (ancestor != null && (ancestor.Target != item || ancestor.Done.Task.IsCompleted))
                        ancestor = ancestor.Parent;
                    if (ancestor != null)
                        continue;
                    if (item.WaitsFor(parent.Target))
                    {
                        cycles++;
                        continue;
                    }
                }
                var delivery = new Delivery(item, publisher, item.Tail, parent);
                if (parent != null)
                    (parent.Target.Pending ??= new List<Delivery>()).Add(delivery);
                item.Tail = delivery.Done.Task;
                (deliveries ??= new()).Add(delivery);
            }
        }
        if (cycles != 0)
            logger.LogWarning("插件 {PluginId} 嵌套发布 {EventType} 时跳过 {Count} 项循环等待的投递。",
                publisher.PluginId, typeof(TEvent).FullName, cycles);
        if (deliveries == null)
            return Task.CompletedTask;
        return Task.WhenAll(deliveries.Select(d => DeliverAsync(d, notification, token)));
    }

    /// <summary>
    /// 按订阅顺序切换线程，在处理前重新验证会话、资源及生命周期。
    /// </summary>
    /// <typeparam name="TEvent">事件类型。</typeparam>
    /// <param name="delivery">当前投递。</param>
    /// <param name="notification">事件数据。</param>
    /// <param name="token">发布取消信号。</param>
    /// <returns>当前订阅投递完成任务。</returns>
    private async Task DeliverAsync<TEvent>(Delivery delivery, TEvent notification, CancellationToken token)
        where TEvent : notnull
    {
        var subscription = (Subscription<TEvent>)delivery.Target;
        var owner = subscription.Owner;
        try
        {
            await delivery.Previous;
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, owner.Ended, owner.Page);
            var cancellation = lifetime.Token;
            if (!AcceptingEvents || subscription.Removed || cancellation.IsCancellationRequested)
                return;
            if (subscription.Thread == PluginEventThread.UIThread)
                await dispatcher.SwitchToMainThreadAsync(cancellation);
            else if (subscription.Thread == PluginEventThread.BackgroundThread)
                await dispatcher.SwitchToBackgroundThreadAsync(cancellation);

            if (!subscription.TryBegin(authorization, delivery.Publisher.PluginId, notification, cancellation))
                return;
            try
            {
                var previous = Current.Value;
                Current.Value = delivery;
                try
                {
                    await CallContext.RunDetachedAsync(() => subscription.Handler(notification, cancellation));
                }
                finally
                {
                    Current.Value = previous;
                }
            }
            finally
            {
                owner.Runtime.LeaveOperation();
            }
        }
        catch (OperationCanceledException error) when (token.IsCancellationRequested || owner.Ended.IsCancellationRequested ||
            owner.Page.IsCancellationRequested || !owner.Runtime.IsRunning || error.CancellationToken.IsCancellationRequested)
        {
            // 取消或停止时跳过排队通知，已经开始的回调已在上方等待结束。
        }
        catch (Exception error)
        {
            logger.LogError(error, "插件 {PluginId} 处理事件 {EventId} 失败。", owner.PluginId, subscription.EventId);
        }
        finally
        {
            lock (_subscriptions)
            {
                subscription.Pending = null;
                if (delivery.Parent is { } parent && !parent.Done.Task.IsCompleted && parent.Target.Pending is { } pending)
                {
                    pending.Remove(delivery);
                    if (pending.Count == 0)
                        parent.Target.Pending = null;
                }
                delivery.Done.TrySetResult();
                if (subscription.Removed && subscription.Tail == delivery.Done.Task)
                    _subscriptions.Remove(subscription);
            }
        }
    }

    #endregion
}
