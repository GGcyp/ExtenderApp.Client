using ExtenderApp.Abstract;

namespace ExtenderApp.Common.Threads
{
    /// <summary>
    /// 保存宿主在界面线程注册服务时捕获的线程和同步上下文。
    /// </summary>
    internal class MainThreadContext : IMainThreadContext
    {
        /// <summary>
        /// 获取宿主的界面线程。
        /// </summary>
        public Thread MainThread { get; }

        /// <summary>
        /// 获取界面线程的同步上下文。
        /// </summary>
        public SynchronizationContext Context { get; }

        /// <summary>
        /// 在启动时捕获当前上下文，拒绝无法将工作调回界面线程的默认上下文。
        /// </summary>
        public MainThreadContext()
        {
            MainThread = Thread.CurrentThread;
            Context = SynchronizationContext.Current
                ?? throw new InvalidOperationException("宿主启动线程缺少界面同步上下文。");
            if (Context.GetType() == typeof(SynchronizationContext))
                throw new InvalidOperationException("默认同步上下文无法调度界面操作。");
        }
    }
}
