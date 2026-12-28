# Shared 0.1.0 与客户端接入核对

> 历史记录，仅用于追溯 0.1.0 的接口和缺口。后续交付与接入条件以 [客户端接入基线](../02-技术实现/公共库项目结构与依赖.md#客户端接入基线) 为准。

**结论**　Shared 首版已交付，客户端尚未切包。集中决策第 1～12 项已确认。公共接口以当时的《Shared 正式契约及协作说明》为准，客户端调整调用方。网关第 32 项已对齐。下列待补能力只影响相应功能，不阻塞其他模块实施。

## 交付基线

核对 《Shared 工程说明》、当时的本地包目录、当时的《首版验证交接》和客户端当前源码。Shared 报告解决方案及独立消费示例 Release 构建通过。客户端仍为 `net8.0-windows8.0`，未接入这些包。未执行客户端编译、跨端运行、升级恢复或 GC 测量。

| 交付物 | 已核对的内容 | 客户端接入边界 |
| --- | --- | --- |
| `ExtenderApp.Contracts` | Results、DisposableObject、HashValue | 桌面目录、视图及其他旧类型不能假定仍随包提供 |
| `ExtenderApp.Plugin.Contracts` | 清单、代理接口、资源权限、事件、生命周期、存储，包内含构建期生成器 | 桌面入口和业务接口另核归属。第 39 项由客户端按公共接口传入用途 |
| `ExtenderApp.Communication` | 连接、路由、请求响应、事件、心跳、重连及追踪 | 宿主负责目标选择、身份恢复、逐次授权及业务状态 |
| `ExtenderApp.Serialization` | 独立仓库产出的本地联调包 | 复核运行时 DLL、原件版本读取及格式化器后再换用 |

四包版本均为 `0.1.0`，运行时目标为 .NET 10。`ExtenderApp.Plugin.Generators` 面向 netstandard2.0，随插件契约包交付。公共库第 48.5.x 项与客户端第 48.5 项改名分别编号，含义独立。

## 客户端适配与公共库待补能力

### 第 38～40 项 · 存储与迁移

- **第 38 项一致。** 插件作用域内调用 `IPluginSerialization.ConfigureSerialization`，经 `ISerializationRegistry` 注册。注册失败中止本次启动并释放作用域。通信连接使用独立构建器，不暴露给插件。
- **第 39 项按公共签名适配。** 客户端接口快照（IPluginDataStorage.cs）已约束 `T : IDataRoot`，用途来自 `static abstract string Purpose`。Shared 接口（IPluginDataStorage.cs）接收 `string purpose`。客户端保留根类型的用途约束，直接调用 `LoadAsync<T>(T.Purpose, ct)`、`SaveAsync<T>(T.Purpose, data, ct)`，移除同名本地接口，不另建兼容层。
- **第 30 项错误码。** 客户端错误码快照（ErrorCodes.cs）中的九个 `storage.*` 常量未随公共包交付。Shared 已记录由 `Plugin.Contracts` 统一承载的建议。接入期间保留原字符串与各错误分支，公共常量交付后移除重复定义。仅 `storage.not_found` 对应明确不存在，其他失败不得初始化空资料。
- **第 40 项阻塞旧版升级写入。** 两端 `IDataSerializationService.Deserialize<T>` 仅返回对象结果。`GetCurrentVersion<T>()` 是当前类型版本，不能证明原件版本。由独立序列化库在完整校验原帧时提供实际源版本，Shared 对齐读取入口后由存储服务同次取得并比较。该能力尚未交付。只有升级写入才备份原件。无法核实版本时禁止覆盖，不自行解析私有帧布局，不缓存迁移标记。

### 第 14、19、45 项 · 桌面专属契约

Shared 的 `IPluginLifecycle` 提供启动和停止，`IPluginEventBus` 提供即时发布与可释放订阅。旧 `IPlugin`、桌面依赖注入、设置页面、退出询问、`ForPage()` 和 `PluginEventThread` 不在公共包中。由桌面契约与服务保留原页面释放、线程调度及退出行为。公共层不依赖 WPF。

按第 45 项及集中决策第 7 项，将查询、提供者、保留策略、清除、`IPrivacyContext` 及配套数据类型集中放在客户端 `ExtenderApp.History.Contracts`。核心按需汇总，插件独立保存，隐私状态仍由原所有者提供。任务控制和具体设置接口同样须核对所属业务模块，不能假定包内已有。不要将桌面专属接口补回公共包。

## 统一接入路径

1. **基础类型。** 使用 `Result.Success`、`Result.Failure` 和显式成功取值。字符串业务值用 `Result.Success<string>`。核对旧构造器、隐式取值、`And`、释放入口和派生类清理逻辑。BT 摘要按内容比较，缺失与全零分开，核对旧资料格式化器及集合去重。路径哈希不单独决定文件身份。
2. **清单与加载。** `PluginInfo` 只承载 ManifestVersion、Id、Title、Desc、Ver、MinContractVersion、Capabilities。桌面保留 RunMode、Startup、Pack、Icon。发布工具先 `ValidateMetadata`，填充生成的能力再 `ValidateCapabilities`，写回保留专属字段。加载时传入宿主版本完整 `Validate`，另查桌面字段。复用 `PluginVersions` 与 `PluginCapabilityInfo.Matches`。保留清单发布工具，避免重复引用代理生成器。
3. **强类型代理。** 业务契约工程直接引用插件契约包。生成的 `PluginBindings.Register` 登记操作与本地工厂，双方在各自连接构建前 `RegisterFormatters`。业务参数按值传递，末尾 `CancellationToken cancellationToken = default` 不入载荷。后台受理返回 `ValueTask<Result<PluginTaskId>>`。任务、会话的资源匹配保留插件标识与 GUID。
4. **跨端调用。** 先选节点和提供者。宿主将 `IRemoteCapabilityTransport`、`IRemoteCapabilityRegistry` 接到 `MessageConnection` 与 `MessageRouter`。发端 `CreateRemote<TContract>`，收端 `RegisterRemote<TContract>` 只绑定逐次授权的本地代理。一个登记范围内同类操作标识唯一，多提供者不能互相覆盖。`ExportCaller`、`EnterCallerScope` 传递并核验调用来源，接收端核验对端身份、原始主体、操作及资源。
5. **传输。** `TransportListener` 支持 Windows 同用户管道、Linux Unix Socket 和跨节点双向 TLS。跨账户系统服务不能假设同用户管道可用。通信协议 V1 的一条消息只用一个序列化 V2 帧，不套资料文件头。请求编号仅供本连接匹配，TraceId 仅追踪。完整发出后取消只结束本地等待。宿主决定是否调用 `ReconnectPolicy`，重连重新认证、按需订阅并查询原任务，不自动重发。
6. **资源。** 单读、互斥写入、池化缓冲和有界并发。默认最大帧 4 MiB、每方向并发 64、请求超时 30 秒。它们是通信默认值，网关业务限额另行生效。解码结果不得引用已归还缓冲，格式化器须可重复调用。高频事件按业务合并，性能结论待实测。

## 分功能缺口与接入次序

| 影响 | 后续工作 |
| --- | --- |
| 第 52 项指定节点 | `ICapabilityService.Get<T>()` 和 `Get<T>(string pluginId)` 均不接收节点。宿主先选定节点，绑定节点作用域的能力服务，再由其创建远端代理。不能将 NodeId 填入 pluginId |
| 第 53.3 项工具发现 | `PluginParameterInfo` 只有 Name 与 Type。生成器已有传输编解码，由 Shared 生成器从同一公开类型补齐嵌套字段、必填、可空性和枚举描述，供助手与 MCP 共用 |
| 网关第 32 项与客户端第 52 项 | 发起端先确定节点和提供者，再预分配 `PluginTaskId` 经业务参数传入。网关按原始主体和完整标识持久化去重，受理返回同一标识。断线查询原节点，不重发。0.1.0 源码中提供者生成的注释仅适用于未预分配的任务，Shared 已记录勘误，不改变标识结构和序列化格式 |
| 桌面切换 | 先核对源码快照之后的新增类型、调用方与旧生成器，再按归属迁出桌面接口。按上述公共签名适配存储，核对 .NET 10 目标、复制路径、包版本及实际 DLL。切换时移除同名项目引用、重复分析器及 DLL 副本。改名另行实施 |

现行对应专题见 Shared 的《契约接入与验证》、《契约诊断与工具结构》、《消息帧与双向路由》与《本机传输与身份核验》。

[返回客户端设计总目录](../客户端设计总目录.md)
