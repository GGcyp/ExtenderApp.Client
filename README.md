# ExtenderApp.Client

Windows 桌面客户端，产品名为 ExtenderApp。日常开发打开 [桌面过滤器](ExtenderApp.Client.Desktop.slnf)，查看历史工程时打开 [共享解决方案](ExtenderApp.Client.sln)。功能、技术实现、界面与美术从[客户端设计总目录](客户端设计文档/客户端设计总目录.md)查阅。

| 目录 | 内容 |
| --- | --- |
| [src/Host](src/Host/ExtenderApp.Client/ExtenderApp.Client.csproj) | WPF 启动项目，生成 `ExtenderApp.Client.exe` |
| [src/Core](src/Core) | 客户端契约、基础设施、服务、日志与 Agent |
| [src/Desktop](src/Desktop) | 主窗口、视图、视图模型和 WPF 插件支持 |
| [src/Plugins](src/Plugins) | 文件管理、助手、节点与 MCP。另有 [播放器](src/Plugins/Media) 和 [BT 下载](src/Plugins/Torrents)，各自的实现与契约分项目维护 |
| [src/Legacy](src/Legacy) | 保留的 LAN、DbEntities 和 Repositoryies 工程，不在桌面过滤器中 |
| [src/Build](src/Build) | 插件清单生成、共享程序集列表与 [发布签名](src/Build/ExtenderApp.Plugin.ManifestGenerator/发布签名.md)。旧的 Plugin.Generators 仍在解决方案外 |
| [lib/Shared](lib/Shared) · [lib/Analyzers](lib/Analyzers) | 四个运行库和仅在编译时加载的插件生成器，更新时从同一批 Release 产物替换 |
| [客户端设计文档](客户端设计文档/客户端设计总目录.md) | 客户端设计、工程布局、决策与评审记录 |

测试插件 `tests/`、基准工程 `benchmarks/` 和隔离测试资料 `.qa/` 仅在本地保留，不纳入 Git 或共享解决方案。

桌面宿主使用 .NET 10。公共库 Release DLL 随仓库交付，无需检出其他项目。第三方依赖仍通过 NuGet 还原。插件构建目标将各插件复制到宿主输出下的 `plugins/<程序集名>/`，正式发行使用独立签名目录。
