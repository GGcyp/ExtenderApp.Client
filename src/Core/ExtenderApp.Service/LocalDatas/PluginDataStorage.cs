using System.Reflection;
using Autofac;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Services;

/// <summary>
/// 按宿主绑定的所有者和序列化实例访问资料，同一文件共用宿主的提交顺序。
/// </summary>
internal sealed class PluginDataStorage : IPluginDataStorage
{
    /// <summary>
    /// 资料归属，不接受业务调用方指定。
    /// </summary>
    private readonly string _ownerId;

    /// <summary>
    /// 当前作用域的序列化入口。
    /// </summary>
    private readonly DataSerializationService _serialization;

    /// <summary>
    /// 宿主唯一的文件读写服务。
    /// </summary>
    private readonly DataFileStorage _files;

    /// <summary>
    /// 为当前所有者创建资料读写入口。
    /// </summary>
    /// <param name="ownerId">宿主保留标识或插件标识。</param>
    /// <param name="serialization">已完成配置的作用域序列化入口。</param>
    /// <param name="files">统一的资料文件服务。</param>
    private PluginDataStorage(string ownerId, DataSerializationService serialization, DataFileStorage files)
    {
        _ownerId = ownerId;
        _serialization = serialization;
        _files = files;
    }

    #region 作用域绑定

    /// <summary>
    /// 仅按内部实现类型提供宿主资料入口，插件枚举公共接口时不会取得宿主身份。
    /// </summary>
    /// <param name="services">宿主根服务集合。</param>
    internal static void RegisterHost(IServiceCollection services)
    {
        services.AddSingleton(provider => new PluginDataStorage(UserDataDirectory.HostId,
            new DataSerializationService(BinarySerialization.CreateBuilder().Build()),
            provider.GetRequiredService<DataFileStorage>()));
    }

    /// <summary>
    /// 在插件首次启动时完成注册与构建，失败由启动流程统一清理。
    /// </summary>
    /// <param name="builder">本次运行的插件容器构建器。</param>
    /// <param name="pluginId">宿主核验过的插件标识。</param>
    /// <param name="entry">本次插件入口。</param>
    internal static void Register(ContainerBuilder builder, string pluginId, IPlugin entry)
    {
        if (!PluginInfo.IsValidId(pluginId))
            throw new InvalidOperationException($"插件资料所有者无效：{pluginId}。");

        var serialization = entry is IPluginSerialization custom
            ? SerializationRegistry.Create(custom)
            : DataSerializationService.Default;
        builder.RegisterInstance(serialization).As<IDataSerializationService>();
        builder.Register(context => new PluginDataStorage(pluginId, serialization, context.Resolve<DataFileStorage>()))
            .As<IPluginDataStorage>().SingleInstance();
    }

    #endregion

    /// <summary>
    /// 用当前作用域的序列化配置和相同的资料归属校验归档，确认后才提交。
    /// </summary>
    /// <typeparam name="T">当前版本根类型。</typeparam>
    /// <param name="source">完整的应用资料。</param>
    /// <param name="restore">是否在校验后提交。</param>
    /// <param name="expected">用户预览过的目标，首次预览时为空。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>已校验的当前资料，恢复时仅在提交后返回。</returns>
    internal async Task<T> ProcessBackupAsync<T>(Stream source, bool restore, RestoreItem? expected,
        CancellationToken token) where T : IDataRoot
    {
        var header = await ApplicationFileHeader.ReadAsync(source, token).ConfigureAwait(false);
        if (!header.IsSuccess)
            throw new InvalidDataException(header.Message);
        var owner = header.Value!.CheckOwner(_ownerId, T.Purpose);
        if (!owner.IsSuccess)
            throw new InvalidDataException(owner.Message);
        var (data, version) = await _serialization.ReadFrameAsync<T>(source, token).ConfigureAwait(false);
        if (!data.IsSuccess)
            throw new InvalidDataException(data.Message);
        if (version is null or <= 0)
            throw new InvalidDataException("无法证明归档中的资料版本。");
        if (!restore)
        {
            var local = await LoadAsync<T>(T.Purpose, token).ConfigureAwait(false);
            if (!local.IsSuccess && local.ErrorCode != StorageErrorCodes.StorageNotFound)
                throw new InvalidDataException(local.Message);
            return data.Value!;
        }
        if (expected == null)
            throw new InvalidOperationException("恢复前必须完成预览。");
        var saved = await _files.SaveAsync(_ownerId, T.Purpose, data.Value!, _serialization, token, expected)
            .ConfigureAwait(false);
        if (!saved.IsSuccess)
            throw new IOException(saved.Message);
        return data.Value!;
    }

    #region 资料读写

    /// <summary>
    /// 按当前根类型的声明检查资料用途并读取完整资料。
    /// </summary>
    /// <typeparam name="T">实现桌面资料根契约的当前结构。</typeparam>
    /// <param name="purpose">业务根类型声明的用途。</param>
    /// <param name="cancellationToken">读取取消令牌。</param>
    /// <returns>经过归属和帧校验的资料或读取错误。</returns>
    public ValueTask<Result<T>> LoadAsync<T>(string purpose, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MatchesPurpose<T>(purpose))
            return Result.Failure<T>("资料用途与业务根类型不符。", errorCode: ErrorCodes.InvalidArgument);
        return _files.ReadAsync<T>(_ownerId, purpose, _serialization, cancellationToken);
    }

    /// <summary>
    /// 按当前根类型的声明检查资料用途并有序提交快照。
    /// </summary>
    /// <typeparam name="T">实现桌面资料根契约的当前结构。</typeparam>
    /// <param name="purpose">业务根类型声明的用途。</param>
    /// <param name="data">提交完成前保持不变的快照。</param>
    /// <param name="cancellationToken">最终提交前的取消令牌。</param>
    /// <returns>实际文件提交结果。</returns>
    public ValueTask<Result> SaveAsync<T>(string purpose, T data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!MatchesPurpose<T>(purpose))
            return Result.Failure("资料用途与业务根类型不符。", errorCode: ErrorCodes.InvalidArgument);
        return _files.SaveAsync(_ownerId, purpose, data, _serialization, cancellationToken);
    }

    /// <summary>
    /// 在没有桌面泛型约束的公共入口核对根类型声明，不另存用途映射。
    /// </summary>
    /// <typeparam name="T">公共接口传入的类型。</typeparam>
    /// <param name="purpose">调用方提供的资料用途。</param>
    /// <returns>当前根类型是否声明了相同用途。</returns>
    private static bool MatchesPurpose<T>(string purpose)
    {
        if (!typeof(IDataRoot).IsAssignableFrom(typeof(T)) || typeof(T).IsAbstract)
            return false;
        var getter = typeof(PluginDataStorage).GetMethod(nameof(GetPurpose), BindingFlags.NonPublic | BindingFlags.Static)!;
        return (string?)getter.MakeGenericMethod(typeof(T)).Invoke(null, null) == purpose;
    }

    /// <summary>
    /// 通过静态接口成员取得用途，支持显式接口实现。
    /// </summary>
    /// <typeparam name="T">实现资料根契约的当前类型。</typeparam>
    /// <returns>该根类型声明的资料用途。</returns>
    private static string GetPurpose<T>() where T : IDataRoot => T.Purpose;

    #endregion
}
