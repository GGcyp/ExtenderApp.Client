using System.Buffers.Binary;
using System.Text;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 描述资料文件的归属，独立于后续的完整序列化帧。
/// </summary>
internal sealed record ApplicationFileHeader
{
    /// <summary>
    /// 文件标识、版本及三个长度字段所占的字节数。
    /// </summary>
    private const int FixedLength = 12;

    /// <summary>
    /// 当前支持的应用文件头版本。
    /// </summary>
    private const ushort Version = 1;

    /// <summary>
    /// 严格读写归属标识，拒绝用替代字符修复无效字节。
    /// </summary>
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>
    /// 获取宿主或插件的稳定标识。
    /// </summary>
    public string OwnerId { get; }

    /// <summary>
    /// 获取资料用途标识。
    /// </summary>
    public string Purpose { get; }

    /// <summary>
    /// 使用资料所有者及用途创建文件头。
    /// </summary>
    /// <param name="ownerId">宿主或插件的稳定标识。</param>
    /// <param name="purpose">资料用途标识。</param>
    public ApplicationFileHeader(string ownerId, string purpose)
    {
        OwnerId = ownerId;
        Purpose = purpose;
    }

    /// <summary>
    /// 按应用文件头第一版格式编码，全部长度为大端序字节数。
    /// </summary>
    /// <returns>仅包含应用文件头的字节数组。</returns>
    public byte[] Encode()
    {
        if (!DataStoragePath.IsValidOwner(OwnerId) || !DataStoragePath.IsValidPurpose(Purpose))
            throw new InvalidOperationException("资料所有者或用途标识无效。");

        int ownerLength = Utf8.GetByteCount(OwnerId);
        int purposeLength = Utf8.GetByteCount(Purpose);
        if (ownerLength > ushort.MaxValue - FixedLength - purposeLength)
            throw new InvalidOperationException("应用文件头长度超过第一版上限。");

        var header = new byte[FixedLength + ownerLength + purposeLength];
        "EAD!"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), Version);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), (ushort)header.Length);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), (ushort)ownerLength);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10), (ushort)purposeLength);
        Utf8.GetBytes(OwnerId, header.AsSpan(FixedLength, ownerLength));
        Utf8.GetBytes(Purpose, header.AsSpan(FixedLength + ownerLength));
        return header;
    }

    /// <summary>
    /// 从当前位置读取并校验应用文件头，成功后流停在序列化帧起点。
    /// </summary>
    /// <param name="stream">由调用方持有的资料流。</param>
    /// <param name="cancellationToken">本次读取的取消令牌。</param>
    /// <returns>已校验的文件头，或指明格式无效、版本不支持的失败结果。</returns>
    public static async ValueTask<Result<ApplicationFileHeader>> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            var prefix = new byte[FixedLength];
            await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
            if (!prefix.AsSpan(0, 4).SequenceEqual("EAD!"u8))
                return Result.Failure<ApplicationFileHeader>("应用文件标识无效。", errorCode: StorageErrorCodes.StorageInvalidHeader);
            if (BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(4)) != Version)
                return Result.Failure<ApplicationFileHeader>("不支持该应用文件头版本。", errorCode: StorageErrorCodes.StorageUnsupportedVersion);

            int length = BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(6));
            int ownerLength = BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(8));
            int purposeLength = BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(10));
            if (ownerLength == 0 || purposeLength == 0 || length != FixedLength + ownerLength + purposeLength)
                return Result.Failure<ApplicationFileHeader>("应用文件头长度无效。", errorCode: StorageErrorCodes.StorageInvalidHeader);

            var identifiers = new byte[length - FixedLength];
            await stream.ReadExactlyAsync(identifiers, cancellationToken).ConfigureAwait(false);
            string ownerId = Utf8.GetString(identifiers, 0, ownerLength);
            string purpose = Utf8.GetString(identifiers, ownerLength, purposeLength);
            if (!DataStoragePath.IsValidOwner(ownerId) || !DataStoragePath.IsValidPurpose(purpose))
                return Result.Failure<ApplicationFileHeader>("资料所有者或用途标识无效。", errorCode: StorageErrorCodes.StorageInvalidHeader);

            return Result.Success(new ApplicationFileHeader(ownerId, purpose));
        }
        catch (EndOfStreamException)
        {
            return Result.Failure<ApplicationFileHeader>("应用文件头不完整。", errorCode: StorageErrorCodes.StorageInvalidHeader);
        }
        catch (DecoderFallbackException)
        {
            return Result.Failure<ApplicationFileHeader>("应用文件头中的标识不是有效的 UTF-8。", errorCode: StorageErrorCodes.StorageInvalidHeader);
        }
    }

    /// <summary>
    /// 按调用目标核对文件归属和用途。
    /// </summary>
    /// <param name="ownerId">当前请求的所有者标识。</param>
    /// <param name="purpose">当前请求的资料用途。</param>
    /// <returns>两项均完全匹配时成功，否则返回归属不符。</returns>
    public Result CheckOwner(string ownerId, string purpose) =>
        OwnerId == ownerId && Purpose == purpose
            ? Result.Success()
            : Result.Failure("文件归属或用途与当前请求不符。", errorCode: StorageErrorCodes.StorageOwnerMismatch);
}
