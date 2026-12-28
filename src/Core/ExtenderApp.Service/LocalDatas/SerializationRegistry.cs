using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization;

namespace ExtenderApp.Services;

/// <summary>
/// 只在插件入口配置期间转交本次构建的格式化器与迁移注册。
/// </summary>
internal sealed class SerializationRegistry : ISerializationRegistry
{
    /// <summary>
    /// 仅当前回调可以使用的构建器。
    /// </summary>
    private SerializationBuilder? _builder;

    /// <summary>
    /// 取得正在配置的构建器，拒绝启动完成后追加注册。
    /// </summary>
    private SerializationBuilder Builder => _builder ?? throw new InvalidOperationException("本次序列化注册已经结束。");

    /// <summary>
    /// 在一次独立构建中收集插件的私有格式化器和迁移规则。
    /// </summary>
    /// <param name="entry">实现了序列化配置接口的插件入口。</param>
    /// <returns>仅供本次运行使用的序列化服务。</returns>
    internal static DataSerializationService Create(IPluginSerialization entry)
    {
        var builder = BinarySerialization.CreateBuilder();
        var registry = new SerializationRegistry { _builder = builder };
        try
        {
            entry.ConfigureSerialization(registry);
        }
        finally
        {
            registry._builder = null;
        }
        return new DataSerializationService(builder.Build());
    }

    /// <summary>
    /// 注册业务数据格式化器。
    /// </summary>
    /// <typeparam name="T">业务数据类型。</typeparam>
    /// <typeparam name="TFormatter">支持并发的格式化器类型。</typeparam>
    public void AddFormatter<T, TFormatter>() where TFormatter : IBinaryFormatter<T>, new() =>
        Builder.AddFormatter<T, TFormatter>();

    /// <summary>
    /// 注册版本化业务数据格式化器。
    /// </summary>
    /// <typeparam name="T">版本化数据类型。</typeparam>
    /// <typeparam name="TFormatter">支持该结构版本的格式化器类型。</typeparam>
    public void AddVersionFormatter<T, TFormatter>() where TFormatter : IVersionFormatter<T>, new() =>
        Builder.AddVersionFormatter<T, TFormatter>();

    /// <summary>
    /// 将一个旧版迁移规则直接绑定到当前根类型。
    /// </summary>
    /// <typeparam name="TOld">旧版结构类型。</typeparam>
    /// <typeparam name="T">当前根类型。</typeparam>
    /// <param name="version">旧版结构号。</param>
    /// <param name="migrate">从旧版直接转换至当前版本的方法。</param>
    public void AddMigration<TOld, T>(int version, Func<TOld, T> migrate) =>
        Builder.AddMigration(version, migrate);
}
