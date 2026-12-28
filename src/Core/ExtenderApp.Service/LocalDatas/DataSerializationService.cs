using System.Buffers;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization;

namespace ExtenderApp.Services;

/// <summary>
/// 仅在所属作用域使用已构建的 V2 序列化实例，读写时不改变注册。
/// </summary>
internal sealed class DataSerializationService : IDataSerializationService
{
    /// <summary>
    /// 不含任何宿主或插件私有注册的公共默认实例。
    /// </summary>
    internal static readonly DataSerializationService Default = new(BinarySerialization.CreateDefault());

    /// <summary>
    /// 当前作用域的序列化实例。
    /// </summary>
    private readonly BinarySerialization _serializer;

    /// <summary>
    /// 将序列化服务绑定到已经完成注册的实例。
    /// </summary>
    /// <param name="serializer">当前作用域的序列化实例。</param>
    internal DataSerializationService(BinarySerialization serializer)
    {
        _serializer = serializer;
    }

    #region 单帧读写

    /// <summary>
    /// 将一份业务数据编码到调用方的缓冲区。
    /// </summary>
    /// <typeparam name="T">业务根类型。</typeparam>
    /// <param name="destination">由调用方管理的帧输出缓冲区。</param>
    /// <param name="data">待编码的业务对象。</param>
    /// <returns>编码结果，不代表已写入文件。</returns>
    public Result Serialize<T>(IBufferWriter<byte> destination, T data)
    {
        try
        {
            if (_serializer.GetCurrentVersion<T>() <= 0)
                return Result.Failure("资料根类型未声明结构版本。", errorCode: StorageErrorCodes.StorageUnsupportedVersion);
            _serializer.Serialize(destination, data);
            return Result.Success();
        }
        catch (UnsupportedVersionException ex)
        {
            return Result.Failure("不支持写入该结构版本。", ex, StorageErrorCodes.StorageUnsupportedVersion);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return Result.Failure("资料无法编码。", ex, StorageErrorCodes.StorageInvalidContent);
        }
    }

    /// <summary>
    /// 读取当前资料根契约声明的结构版本，只用于与实测源版本比较。
    /// </summary>
    /// <typeparam name="T">当前业务根类型。</typeparam>
    /// <returns>当前资料结构版本号。</returns>
    internal int GetCurrentVersion<T>() => _serializer.GetCurrentVersion<T>();

    /// <summary>
    /// 在同一次解码中取得迁移前根版本，完整帧和业务内容均有效后才交付结果。
    /// </summary>
    /// <typeparam name="T">预期的业务根类型。</typeparam>
    /// <param name="frame">仅在本次调用期间有效的帧。</param>
    /// <param name="sourceVersion">帧内实际根版本，失败或无法证明时为空。</param>
    /// <returns>完整对象或具体失败结果。</returns>
    public Result<T> Deserialize<T>(ReadOnlySequence<byte> frame, out int? sourceVersion)
    {
        sourceVersion = null;
        try
        {
            int current = GetCurrentVersion<T>();
            if (current <= 0)
                return Result.Failure<T>("资料根类型未声明结构版本。", errorCode: StorageErrorCodes.StorageUnsupportedVersion);
            var value = _serializer.Deserialize<T>(frame, out int? version);
            if (version > current)
                return Result.Failure<T>("资料由更新的结构版本写入。", errorCode: StorageErrorCodes.StorageUnsupportedVersion);
            if (value is null || value is IDataRoot root && !root.IsValidForStorage())
                return Result.Failure<T>("资料未通过业务内容校验。", errorCode: StorageErrorCodes.StorageInvalidContent);
            sourceVersion = version;
            return Result.Success<T>(value);
        }
        catch (UnsupportedVersionException ex)
        {
            return Result.Failure<T>("资料结构版本不受支持。", ex, StorageErrorCodes.StorageUnsupportedVersion);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException)
        {
            return Result.Failure<T>("资料帧不完整或格式无效。", ex, StorageErrorCodes.StorageInvalidFrame);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return Result.Failure<T>("资料内容或迁移结果无效。", ex, StorageErrorCodes.StorageInvalidContent);
        }
    }

    #endregion

    #region 文件帧读取

    /// <summary>
    /// 从应用文件头后读取有界帧，完成解码后归还缓冲。
    /// </summary>
    /// <typeparam name="T">预期的业务根类型。</typeparam>
    /// <param name="source">定位在应用文件头之后的资料文件。</param>
    /// <param name="token">取消读取的令牌。</param>
    /// <returns>解码结果和同次取得的原件根版本。</returns>
    internal async ValueTask<(Result<T> Data, int? SourceVersion)> ReadFrameAsync<T>(Stream source, CancellationToken token)
    {
        long length = source.Length - source.Position;
        // 用公开的最小帧长度为帧头预留空间，实际载荷限制仍由库校验。
        if (length <= 0 || length > new SerializationOptions().MaxPayloadBytes + _serializer.GetDefaulLength<T>())
            return (Result.Failure<T>("资料帧长度无效。", errorCode: StorageErrorCodes.StorageInvalidFrame), null);

        byte[] buffer = ArrayPool<byte>.Shared.Rent((int)length);
        try
        {
            await source.ReadExactlyAsync(buffer.AsMemory(0, (int)length), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var result = Deserialize<T>(new ReadOnlySequence<byte>(buffer, 0, (int)length), out int? version);
            return (result, version);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }
    }

    #endregion
}
