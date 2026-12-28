using System.Reflection;
using System.Collections.Frozen;
using System.Runtime.Loader;

namespace ExtenderApp.Common.Scopes
{
    /// <summary>
    /// 插件加载上下文，复用宿主程序集并按插件路径解析私有依赖。
    /// </summary>
    public sealed class ScopeLoadContext : AssemblyLoadContext
    {
        /// <summary>
        /// 插件打包时排除、运行时统一从宿主解析的程序集简单名称。
        /// </summary>
        private static readonly FrozenSet<string> SharedAssemblies = ReadSharedAssemblies();

        /// <summary>
        /// 根据当前插件入口及其依赖清单解析托管库和原生库。
        /// </summary>
        private readonly AssemblyDependencyResolver _resolver;

        /// <summary>
        /// 当前插件清单指定的私有依赖目录。
        /// </summary>
        private readonly string _packDirectory;

        /// <summary>
        /// 为当前插件创建独立加载上下文，不预加载私有依赖。
        /// </summary>
        /// <param name="pluginPath">插件入口程序集的完整路径。</param>
        /// <param name="pack">清单指定的相对依赖目录。</param>
        public ScopeLoadContext(string pluginPath, string pack) : base($"PluginLoadContext:{pluginPath}", isCollectible: true)
        {
            _resolver = new AssemblyDependencyResolver(pluginPath);
            _packDirectory = Path.Combine(Path.GetDirectoryName(pluginPath)!, pack);
        }

        /// <summary>
        /// 从宿主程序集的嵌入资源读取构建时使用的共享清单。
        /// </summary>
        /// <returns>供所有插件复用的只读程序集名称集合。</returns>
        private static FrozenSet<string> ReadSharedAssemblies()
        {
            using var stream = typeof(ScopeLoadContext).Assembly.GetManifestResourceStream("ExtenderApp.Plugin.SharedAssemblies.txt")
                ?? throw new InvalidOperationException("宿主缺少插件共享程序集清单。");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 从宿主实际装配公共契约的上下文取得共享类型，其余依赖按插件部署布局解析。
        /// </summary>
        /// <param name="assemblyName">请求的程序集名称。</param>
        /// <returns>已解析的程序集，框架或卫星程序集交由运行时处理。</returns>
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name!;
            // 宿主在自己的上下文中装配 lib 和 pack，此上下文也能解析默认上下文中的契约。
            if (SharedAssemblies.Contains(name))
                return GetLoadContext(typeof(ScopeLoadContext).Assembly)!.LoadFromAssemblyName(assemblyName);

            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            if (path != null)
                return LoadFromAssemblyPath(path);

            if (!string.IsNullOrEmpty(assemblyName.CultureName))
                return null;

            var privatePath = Path.Combine(_packDirectory, name + ".dll");
            if (File.Exists(privatePath))
                return LoadFromAssemblyPath(privatePath);

            // 标准框架由运行时统一解析，缺失的插件库不得绑定到其他插件或宿主的同名私有库。
            if (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Presentation", StringComparison.Ordinal) ||
                name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal) || name.StartsWith("Microsoft.VisualBasic", StringComparison.Ordinal) ||
                name is "mscorlib" or "netstandard" or "System" or "WindowsBase" or "WindowsFormsIntegration" or
                "Microsoft.CSharp" or "UIAutomationClient" or "UIAutomationTypes" or "UIAutomationProvider" or
                "ReachFramework" or "Accessibility" or "DirectWriteForwarder")
                return null;

            throw new FileNotFoundException($"插件 {Name} 缺少私有依赖 {assemblyName}。", privatePath);
        }

        /// <summary>
        /// 按插件部署的运行时资产解析原生依赖。
        /// </summary>
        /// <param name="unmanagedDllName">请求的原生库名。</param>
        /// <returns>已加载的库句柄，未命中时交由系统解析。</returns>
        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return libraryPath == null ? IntPtr.Zero : LoadUnmanagedDllFromPath(libraryPath);
        }
    }
}
