using ExtenderApp.Plugin.Contracts;
using System.Reflection;
using System.Runtime.Loader;

namespace ExtenderApp.Contracts
{
    /// <summary>
    /// 描述宿主从清单登记的插件信息，不持有运行实例。
    /// </summary>
    public sealed class PluginDetails
    {
        /// <summary>
        /// 插件信息对象
        /// </summary>
        private readonly PluginInfo _pluginInfo;

        /// <summary>
        /// 与公共清单配套的桌面入口配置。
        /// </summary>
        private readonly DesktopPluginInfo _desktop;

        /// <summary>
        /// 获取已校验的清单格式编号。
        /// </summary>
        public int ManifestVersion => _pluginInfo.ManifestVersion!.Value;

        /// <summary>
        /// 获取插件要求的最低宿主契约版本。
        /// </summary>
        public string MinContractVersion => _pluginInfo.MinContractVersion!;

        /// <summary>
        /// 获取插件清单中的稳定标识。
        /// </summary>
        public string Id => _pluginInfo.Id!;

        /// <summary>
        /// 获取插件清单中声明的运行方式。
        /// </summary>
        public PluginRunMode? RunMode => _desktop.RunMode;

        /// <summary>
        /// 获取构建时生成的公开能力声明。
        /// </summary>
        public IReadOnlyList<PluginCapabilityInfo> Capabilities => _pluginInfo.Capabilities!;

        /// <summary>
        /// 获取插件标题
        /// </summary>
        public string? Title => _pluginInfo.Title;

        /// <summary>
        /// 获取插件描述
        /// </summary>
        public string? Description => _pluginInfo.Desc;

        /// <summary>
        /// 获取插件版本号
        /// </summary>
        public Version? Version { get; }

        /// <summary>
        /// 获取插件启动DLL文件路径
        /// </summary>
        public string? StartupDll => _desktop.Startup;

        /// <summary>
        /// 获取插件打包路径
        /// </summary>
        public string? PackPath => _desktop.Pack;

        /// <summary>
        /// 获取已登记的插件部署目录。
        /// </summary>
        public string PluginFolderPath { get; }

        /// <summary>
        /// 获取清单中的插件图标。
        /// </summary>
        public string? PluginIcon => _desktop.Icon;

        /// <summary>
        /// 从已校验的发布清单和实际部署目录创建插件详情。
        /// </summary>
        /// <param name="info">通过校验的插件清单。</param>
        /// <param name="desktop">已校验的桌面配置。</param>
        /// <param name="pluginFolderPath">插件部署目录的完整路径。</param>
        public PluginDetails(PluginInfo info, DesktopPluginInfo desktop, string pluginFolderPath)
        {
            _pluginInfo = info;
            _desktop = desktop;
            PluginFolderPath = pluginFolderPath;
            Version = new Version(info.Ver!);
        }
    }
}
