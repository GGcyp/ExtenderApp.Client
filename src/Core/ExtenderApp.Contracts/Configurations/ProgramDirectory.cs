using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ExtenderApp.Contracts
{
    /// <summary>
    /// 提供程序部署路径，读取路径时不创建安装目录下的文件夹。
    /// </summary>
    public static class ProgramDirectory
    {
        /// <summary>
        /// 默认的文本编码（UTF-8）。
        /// </summary>
        public static Encoding DefaultEncoding = Encoding.UTF8;

        #region 部署目录名称

        /// <summary>
        /// 动态库（主程序库）的目录名（相对于应用根目录）。
        /// 对应的完整路径可通过 <see cref="LibPath"/> 获取。
        /// </summary>
        public const string LIBNAME = "lib";

        /// <summary>
        /// 插件文件的目录名（相对于应用根目录）。
        /// 对应的完整路径可通过 <see cref="PluginPath"/> 获取。
        /// </summary>
        public const string PLUGINSNAME = "plugins";

        /// <summary>
        /// 依赖包（pack）目录名（相对于应用根目录）。
        /// 对应的完整路径可通过 <see cref="PackPath"/> 获取。
        /// </summary>
        public const string PACKNAME = "pack";

        /// <summary>
        /// 旧版资料目录名，仅供尚未迁移的本地数据服务定位原目录。
        /// </summary>
        public const string DATANAME = "data";

        /// <summary>
        /// 插件初始化文件名。
        /// </summary>
        public const string PLUGININITENAME = "init.json";

        #endregion

        #region 部署路径

        /// <summary>
        /// 应用程序根目录（解析结果）。例如可为 AppContext.BaseDirectory、EntryAssembly 目录或当前工作目录的回退值。
        /// </summary>
        public static string AppRootPath { get; }

        /// <summary>
        /// 主程序动态库目录的完整路径。
        /// </summary>
        public static string LibPath { get; }

        /// <summary>
        /// 插件部署目录的完整路径，与用户资料目录分开。
        /// </summary>
        public static string PluginPath { get; }

        /// <summary>
        /// 旧版资料目录的完整路径，新资料由 <see cref="UserDataDirectory"/> 定位。
        /// </summary>
        public static string DataPath { get; }

        /// <summary>
        /// 宿主共享依赖包目录的完整路径。
        /// </summary>
        public static string PackPath { get; }

        /// <summary>
        /// 首次访问时根据应用根目录计算各部署路径。
        /// </summary>
        static ProgramDirectory()
        {
            AppRootPath = ResolveAppRootPath();
            LibPath = Path.Combine(AppRootPath, LIBNAME);
            PluginPath = Path.Combine(AppRootPath, PLUGINSNAME);
            DataPath = Path.Combine(AppRootPath, DATANAME);
            PackPath = Path.Combine(AppRootPath, PACKNAME);
        }

        /// <summary>
        /// 依次从应用基目录、入口程序集、执行程序集和工作目录解析程序根目录。
        /// </summary>
        /// <returns>应用程序根路径，保留卷根目录必需的分隔符。</returns>
        private static string ResolveAppRootPath()
        {
            // 1) 优先使用 AppContext.BaseDirectory（大多数托管/控制台/桌面应用正确）
            var baseDir = AppContext.BaseDirectory;
            if (!string.IsNullOrEmpty(baseDir))
            {
                return Path.TrimEndingDirectorySeparator(baseDir);
            }

            // 2) 使用 EntryAssembly 的位置（可用于 exe 主程序集）
            var entryLocation = Assembly.GetEntryAssembly()?.Location;
            if (!string.IsNullOrEmpty(entryLocation))
            {
                var dir = Path.GetDirectoryName(entryLocation);
                if (!string.IsNullOrEmpty(dir))
                    return dir;
            }

            // 3) 使用当前执行程序集的位置（当被加载为库时有帮助）
            var execLocation = Assembly.GetExecutingAssembly()?.Location;
            if (!string.IsNullOrEmpty(execLocation))
            {
                var dir = Path.GetDirectoryName(execLocation);
                if (!string.IsNullOrEmpty(dir))
                    return dir;
            }

            // 4) 最后回退到当前工作目录
            return Directory.GetCurrentDirectory();
        }

        #endregion

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern IntPtr LoadLibrary(string lpFileName);
    }
}
