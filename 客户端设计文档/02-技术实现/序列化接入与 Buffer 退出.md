# 序列化接入与 Buffer 退出

[迁移前源码记录](../04-工程与源码核对/迁移前源码与接入差距.md#序列化接入与-buffer-退出) · [现有工程布局](../04-工程与源码核对/客户端工程布局.md)

**结论**　[ExtenderApp.Serialization 原评估版本](https://github.com/GGcyp/ExtenderApp.Serialization/tree/7165678049c73a1d7d82f016edac96d60d664878) 支持 `net8.0` 和 `net10.0`。第 35 项已将宿主发行目标和第 21 项引用目标统一为 .NET 10。库以 `System.Buffers` 为基础，无需独立的 ExtenderApp.Buffer。当前应用中的二进制实现、压缩头、缓冲接口仍有独立的迁移工作。

## 第 36 项 · 序列化实例、契约注册与迁移规则归属（已确认，B 方案）

宿主按第 21、35 项统一提供 `ExtenderApp.Serialization` DLL、公共默认配置和实例创建机制。宿主私有配置归根作用域，播放器与 BT 插件的私有配置分别归各自的插件作用域。

1. 插件首次启动时，宿主在该作用域内通过可选的 `IPluginSerialization` 收集业务契约、格式化器和迁移规则，再构建序列化实例。无自定义注册的插件可复用公共默认实例。公共默认实例不含宿主或其他插件的私有注册。
2. 同一作用域内的读写复用已构建的实例，构建后不再追加注册。离页或关闭窗口不释放实例。完成最后一次保存并释放插件作用域时解除实例引用，插件不负责释放共享默认实例。
3. 资料所有者定义根类型、字段及版本迁移规则，按[第 32 项](带帧头的业务结构V1.md)为每个受支持的旧版本直接注册到当前版本的迁移。序列化库负责 V2 帧、格式化和版本转换。[存储服务](目录归属与可靠保存.md)负责应用文件头、可靠写入、备份和恢复。

## 第 38 项 · 序列化注册接口与依赖边界（已确认，B 方案）

`ExtenderApp.Plugin.Contracts` 定义以下两个接口。格式化器的泛型约束直接使用宿主统一提供的 `ExtenderApp.Serialization.dll` 中的接口，插件不重复打包该 DLL。

```csharp
public interface IPluginSerialization
{
    void ConfigureSerialization(ISerializationRegistry registry);
}

public interface ISerializationRegistry
{
    void AddFormatter<T, TFormatter>()
        where TFormatter : IBinaryFormatter<T>, new();

    void AddVersionFormatter<T, TFormatter>()
        where TFormatter : IVersionFormatter<T>, new();

    void AddMigration<TOld, T>(int version, Func<TOld, T> migrate);
}
```

1. **发现与调用。** 实现 `IPlugin` 的入口类按需同时实现 `IPluginSerialization`。宿主直接检查入口实例，不扫描程序集，不增加清单字段。每个插件作用域首次启动时，在构建序列化实例前同步调用一次，传入宿主实现的注册接口。
2. **注册范围。** 普通业务契约通过特性声明，无需重复注册。`AddFormatter` 注册普通格式化器，`AddVersionFormatter` 注册版本格式化器。`AddMigration` 的 `version` 是旧结构版本号，`migrate` 将该版本的 `TOld` 直接转换为当前根类型 `T`。
3. **构建边界。** 宿主将注册调用直接转交该作用域的 `SerializationBuilder`，统一管理公共配置和 `Build()`。插件不取得构建器。无自定义注册时沿用第 36 项的公共默认实例复用规则。
4. **失败处理。** 注册冲突、参数错误、注册回调抛出异常或构建失败时，宿主报告插件标识和具体原因，终止该插件启动，不回退到公共默认实例。按[第 13 项](插件加载与生命周期.md)仅清理本次创建的资源，异步释放已创建的插件作用域。

## 第 40 项 · 反序列化时返回原结构版本（已确认，B 方案）

序列化库需在同一次反序列化中返回转换前读到的根结构版本和转换后的业务对象。公共序列化服务将原版本提供给存储服务的原件校验流程，当前版本按 `GetCurrentVersion<T>()` 取得。无需再次解析帧，也不能用迁移后对象的版本推断原版本。应用文件头版本、帧协议版本均不参与该比较。

[Shared 0.2.0](公共库项目结构与依赖.md) 已提供 `out int? sourceVersion` 的完整读帧重载。备份判断与文件操作见[目录归属与可靠保存](目录归属与可靠保存.md)。

## 分步接入

1. **固定 DLL 来源（第 21、35 项已确认，B 方案）。** 宿主统一引用并随发行版交付 `lib/Shared/ExtenderApp.Serialization.dll`。以[DLL 核对记录](../06-历史资料/序列化%20DLL%20样本.md#dll-核对记录)追溯历史样本，接入前复核实际引用文件的哈希、公开接口与帧定义。插件通过公共序列化服务使用，不重复打包该库。
2. **划定格式。** 新数据按[带帧头的业务结构 V1](带帧头的业务结构V1.md)设计。旧程序尚未完成，首版不预设历史兼容层。新版库提供的旧版读取入口不能证明兼容主仓所有自定义格式。发现历史文件时保留原件，不默认为空数据。确有转换需求时先核对原始模型与样本，再决定是否单独迁移。
3. **逐个切换调用者。** 区分本地数据、压缩封包和网络传输。维护一份业务状态，避免新旧实现同时写同一目标。每次切换记录生产方、消费方、读取失败处理和可回退版本。
4. **退出主仓 Buffer。** 清点 `src/Core/ExtenderApp.Abstract/Networks`、`src/Core/ExtenderApp.Common/NetWorks`、IO、压缩、线程、缓存和调度器中的缓冲区借用与释放。需要连续内存或对象池的地方分别核对所有权，不能仅删除项目引用。另列 `BenchRunner` 和 `ExtenderApp.Test` 的旧接口调用，按授权分别处理。

[返回客户端设计总目录](../客户端设计总目录.md)
