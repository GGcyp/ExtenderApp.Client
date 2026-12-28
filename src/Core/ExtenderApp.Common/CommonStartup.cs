using ExtenderApp.Common.Caches;
using ExtenderApp.Common.Hash;
using ExtenderApp.Common.Networks;
using ExtenderApp.Common.Startups;
using ExtenderApp.Common.Threads;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Common
{
    /// <summary>
    /// 通用层启动类，继承自Startup基类
    /// </summary>
    public class CommonStartup : Startup
    {
        /// <summary>
        /// 注册宿主共用的基础服务。
        /// </summary>
        /// <param name="services">宿主服务集合。</param>
        public override void AddService(IServiceCollection services)
        {
            services.AddIO();
            services.AddNetwork();
            services.AddSerializations();
            services.AddCache();
            services.AddMainThreadContext();
            services.AddStartupExecuter();
            services.AddCompressions();
        }
    }
}
