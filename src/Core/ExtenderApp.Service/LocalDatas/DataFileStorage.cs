using System.Buffers;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.Plugin.Contracts;
using Microsoft.Extensions.Logging;

namespace ExtenderApp.Services;

/// <summary>
/// 负责应用文件头及同一资料的有序提交，不缓存插件的业务对象。
/// </summary>
internal sealed class DataFileStorage
{
    /// <summary>
    /// 每个目标路径最后一次已登记读写的完成信号，路径由所有者和用途唯一确定。
    /// </summary>
    private readonly Dictionary<string, Task> _tails = new(StringComparer.Ordinal);

    /// <summary>
    /// 用于记录临时文件清理失败，不输出资料内容。
    /// </summary>
    private readonly ILogger<DataFileStorage> _logger;

    /// <summary>
    /// 创建宿主共享的文件存储服务。
    /// </summary>
    /// <param name="logger">宿主诊断日志。</param>
    public DataFileStorage(ILogger<DataFileStorage> logger)
    {
        _logger = logger;
    }

    #region 资料排队

    /// <summary>
    /// 在开始工作前按路径确定顺序，前序失败或取消不阻止下一项。
    /// </summary>
    /// <typeparam name="TResult">本次操作的结果类型。</typeparam>
    /// <param name="path">已校验的资料路径。</param>
    /// <param name="work">只执行一次的后台读写操作。</param>
    /// <param name="token">操作取消令牌。</param>
    /// <returns>当前读写的实际结果。</returns>
    private async ValueTask<TResult> RunOrderedAsync<TResult>(string path, Func<Task<TResult>> work,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_tails)
        {
            previous = _tails.GetValueOrDefault(path, Task.CompletedTask);
            _tails[path] = completion.Task;
        }

        try
        {
            // 排队后即使已取消，也要先等前序结束，防止后继越过它。
            await previous.ConfigureAwait(false);
            return await Task.Run(work, token).ConfigureAwait(false);
        }
        finally
        {
            lock (_tails)
            {
                if (ReferenceEquals(_tails[path], completion.Task))
                    _tails.Remove(path);
            }
            completion.SetResult();
        }
    }

    /// <summary>
    /// 所有者停止提交新工作后，等待其全部已排队操作结束，结果仍由各发起方接收。
    /// </summary>
    /// <param name="ownerId">宿主或插件标识。</param>
    /// <returns>该所有者在途操作的完成信号。</returns>
    internal Task DrainAsync(string ownerId)
    {
        lock (_tails)
        {
            if (_tails.Count == 0)
                return Task.CompletedTask;

            string directory = DataStoragePath.GetOwnerDirectory(ownerId);
            return Task.WhenAll(_tails.Where(pair => Path.GetDirectoryName(pair.Key) == directory)
                .Select(pair => pair.Value));
        }
    }

    #endregion

    #region 读取资料

    /// <summary>
    /// 等待此前提交的写入，随后在后台读取根类型对应的资料。
    /// </summary>
    /// <typeparam name="T">当前业务根类型。</typeparam>
    /// <param name="ownerId">由宿主绑定的所有者。</param>
    /// <param name="purpose">当前根类型声明的用途。</param>
    /// <param name="serialization">本次作用域的序列化服务。</param>
    /// <param name="cancellationToken">读取取消令牌。</param>
    /// <returns>有效的业务对象或明确的读取错误。</returns>
    internal ValueTask<Result<T>> ReadAsync<T>(string ownerId, string purpose,
        DataSerializationService serialization, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = DataStoragePath.Resolve(ownerId, purpose);
        if (path == null)
            return ValueTask.FromResult(Result.Failure<T>("资料标识或用途无效。", errorCode: ErrorCodes.InvalidArgument));

        return RunOrderedAsync(path, async () =>
        {
            var opened = OpenOriginal(ownerId, path);
            if (!opened.IsSuccess)
                return Result.Failure<T>(opened.Message, opened.ResultException, opened.ErrorCode);
            await using var file = opened.Value!;
            var (data, _) = await ReadCoreAsync<T>(file, ownerId, purpose, serialization, cancellationToken)
                .ConfigureAwait(false);
            return data;
        }, cancellationToken);
    }

    /// <summary>
    /// 在限定的资料目录打开目标，只有文件或目录明确缺失才允许创建。
    /// </summary>
    /// <param name="ownerId">资料所有者。</param>
    /// <param name="path">已验证的绝对路径。</param>
    /// <returns>由调用方持有至读写结束的原件。</returns>
    private static Result<FileStream> OpenOriginal(string ownerId, string path)
    {
        try
        {
            DataStoragePath.PrepareDirectory(ownerId, path, false);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return Result.Failure<FileStream>("资料目标不是普通文件。", errorCode: StorageErrorCodes.StorageAccessDenied);
            return Result.Success(StorageFileIdentity.OpenOriginal(path));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Result.Failure<FileStream>("资料文件不存在。", errorCode: StorageErrorCodes.StorageNotFound);
        }
        catch (UnauthorizedAccessException ex)
        {
            return Result.Failure<FileStream>("无法访问资料文件。", ex, StorageErrorCodes.StorageAccessDenied);
        }
        catch (IOException ex)
        {
            return Result.Failure<FileStream>("打开资料文件失败。", ex, StorageErrorCodes.StorageReadFailed);
        }
    }

    /// <summary>
    /// 在同一次读取中校验归属、完整帧、结构版本和迁移后的业务内容。
    /// </summary>
    /// <typeparam name="T">当前根类型。</typeparam>
    /// <param name="file">已经打开并禁止并发写入的资料原件。</param>
    /// <param name="ownerId">宿主或插件标识。</param>
    /// <param name="purpose">根类型声明的用途。</param>
    /// <param name="serialization">当前作用域的序列化入口。</param>
    /// <param name="token">读取取消令牌。</param>
    /// <returns>业务内容与帧内的实际源版本，失败时不提供版本。</returns>
    private static async Task<(Result<T> Data, int? SourceVersion)> ReadCoreAsync<T>(FileStream file,
        string ownerId, string purpose, DataSerializationService serialization, CancellationToken token)
    {
        try
        {
            var header = await ApplicationFileHeader.ReadAsync(file, token).ConfigureAwait(false);
            if (!header.IsSuccess)
                return (Result.Failure<T>(header.Message, header.ResultException, header.ErrorCode), null);
            var ownership = header.Value!.CheckOwner(ownerId, purpose);
            if (!ownership.IsSuccess)
                return (Result.Failure<T>(ownership.Message, errorCode: ownership.ErrorCode), null);
            var (result, version) = await serialization.ReadFrameAsync<T>(file, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!result.IsSuccess)
                return (result, null);
            if (file.Position != file.Length)
                return (Result.Failure<T>("资料帧后存在多余数据。", errorCode: StorageErrorCodes.StorageInvalidFrame), null);
            if (version is null or <= 0)
                return (Result.Failure<T>("无法核实原件结构版本，已保留原件。",
                    errorCode: StorageErrorCodes.StorageUnsupportedVersion), null);
            return (result, version);
        }
        catch (EndOfStreamException ex)
        {
            return (Result.Failure<T>("资料帧不完整。", ex, StorageErrorCodes.StorageInvalidFrame), null);
        }
        catch (UnauthorizedAccessException ex)
        {
            return (Result.Failure<T>("无法读取资料文件。", ex, StorageErrorCodes.StorageAccessDenied), null);
        }
        catch (IOException ex)
        {
            return (Result.Failure<T>("读取资料文件失败。", ex, StorageErrorCodes.StorageReadFailed), null);
        }
    }

    #endregion

    #region 有序提交

    /// <summary>
    /// 先登记提交顺序，再生成快照帧并核验原件。清除时由业务方停止旧快照提交并按相同顺序保存清除结果。
    /// </summary>
    /// <typeparam name="T">当前版本的业务根类型。</typeparam>
    /// <param name="ownerId">由宿主绑定的资料所有者。</param>
    /// <param name="purpose">当前根类型声明的用途。</param>
    /// <param name="data">保存完成前保持不变的快照。</param>
    /// <param name="serialization">当前资料的序列化服务。</param>
    /// <param name="cancellationToken">最终提交前的取消令牌。</param>
    /// <param name="expected">恢复时绑定用户已确认的目标状态，普通保存时为空。</param>
    /// <returns>可靠提交结果。无法核实原件结构版本时保留原件。</returns>
    internal ValueTask<Result> SaveAsync<T>(string ownerId, string purpose, T data,
        DataSerializationService serialization, CancellationToken cancellationToken, RestoreItem? expected = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = DataStoragePath.Resolve(ownerId, purpose);
        if (path == null)
            return ValueTask.FromResult(Result.Failure("资料标识或用途无效。", errorCode: ErrorCodes.InvalidArgument));
        if (data is null)
            return ValueTask.FromResult(Result.Failure("业务根资料不能为空。", errorCode: StorageErrorCodes.StorageInvalidContent));

        return RunOrderedAsync(path, async () =>
        {
            var frame = new ArrayBufferWriter<byte>();
            var encoded = serialization.Serialize(frame, data);
            if (!encoded.IsSuccess)
                return encoded;
            cancellationToken.ThrowIfCancellationRequested();
            var incoming = serialization.Deserialize<T>(new ReadOnlySequence<byte>(frame.WrittenMemory), out int? written);
            if (!incoming.IsSuccess)
                return (Result)incoming;
            int current = serialization.GetCurrentVersion<T>();
            if (written != current)
                return Result.Failure("生成的结构版本与当前契约不一致。", errorCode: StorageErrorCodes.StorageUnsupportedVersion);

            var opened = OpenOriginal(ownerId, path);
            if (!opened.IsSuccess && opened.ErrorCode != StorageErrorCodes.StorageNotFound)
                return (Result)opened;
            await using var original = opened.Value;
            if (expected != null && (expected.Target != path || expected.Overwrite != opened.IsSuccess ||
                !expected.CanRestore || opened.IsSuccess && expected.Original == null))
                return Result.Failure("目标已变化，请重新预览。", errorCode: StorageErrorCodes.StorageWriteFailed);

            int? upgradeFrom = null;
            if (original != null)
            {
                var (previous, source) = await ReadCoreAsync<T>(original, ownerId, purpose, serialization, cancellationToken)
                    .ConfigureAwait(false);
                if (!previous.IsSuccess)
                    return (Result)previous;
                if (source < current)
                    upgradeFrom = source;
            }
            return await CommitAsync(path, new ApplicationFileHeader(ownerId, purpose), frame.WrittenMemory,
                original, upgradeFrom, expected?.Original, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    /// <summary>
    /// 在目标目录写入独占临时文件，刷新并关闭后再执行一次文件提交。
    /// </summary>
    /// <param name="path">已限定归属的目标路径。</param>
    /// <param name="header">本次资料的应用文件头。</param>
    /// <param name="frame">提交时固定的完整帧。</param>
    /// <param name="original">完整校验后的原件，首次创建时为空。</param>
    /// <param name="upgradeFrom">需要备份的原件根版本，同版或新建时为空。</param>
    /// <param name="expected">恢复操作绑定的原件身份和摘要。</param>
    /// <param name="token">文件提交前的取消令牌。</param>
    /// <returns>提交结果，失败时不删除原文件。</returns>
    private async ValueTask<Result> CommitAsync(string path, ApplicationFileHeader header,
        ReadOnlyMemory<byte> frame, FileStream? original, int? upgradeFrom, string? expected, CancellationToken token)
    {
        string? pending = null;
        try
        {
            token.ThrowIfCancellationRequested();
            DataStoragePath.PrepareDirectory(header.OwnerId, path, original == null);
            if (original != null)
            {
                if (expected != null && await StorageFileIdentity.OriginalIdentityAsync(original, token).ConfigureAwait(false) != expected)
                    return Result.Failure("预览后原件已变化，请重新确认。", errorCode: StorageErrorCodes.StorageWriteFailed);
            }
            await using var backup = upgradeFrom is int version
                ? await BackupOriginalAsync(original!, version, token).ConfigureAwait(false)
                : null;
            string temporary = Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}.tmp");
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
            {
                pending = temporary;
                await output.WriteAsync(header.Encode(), token).ConfigureAwait(false);
                await output.WriteAsync(frame, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                output.Flush(flushToDisk: true);
            }

            token.ThrowIfCancellationRequested();
            if (original == null)
                File.Move(temporary, path, overwrite: false);
            else
            {
                StorageFileIdentity.EnsureSameFile(original);
                File.Replace(temporary, path, null);
            }
            pending = null;
            return Result.Success();
        }
        catch (UnauthorizedAccessException ex)
        {
            return Result.Failure("没有权限写入资料。", ex, errorCode: StorageErrorCodes.StorageAccessDenied);
        }
        catch (IOException ex)
        {
            return Result.Failure("资料备份、写入或替换失败，已保留原件。", ex, errorCode: StorageErrorCodes.StorageWriteFailed);
        }
        finally
        {
            if (pending != null)
            {
                try
                {
                    File.Delete(pending);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning("本次资料临时文件未能清理，错误类型为 {ErrorType}。", ex.GetType().Name);
                }
            }
        }
    }

    /// <summary>
    /// 升级前原样保留已校验的完整应用文件，重试只复用内容完全一致的同名备份。
    /// </summary>
    /// <param name="original">保持打开的原件，包含应用头和完整序列化帧。</param>
    /// <param name="version">同次解码取得的实际源结构号。</param>
    /// <param name="token">最终提交前的取消令牌。</param>
    /// <returns>直至原件替换完成前保持只读的备份文件。</returns>
    private static async Task<FileStream> BackupOriginalAsync(FileStream original, int version, CancellationToken token)
    {
        StorageFileIdentity.EnsureSameFile(original);
        string directory = Path.GetDirectoryName(original.Name)!;
        string backup = Path.ChangeExtension(original.Name, $"v{version}.dat.bak");
        if (!File.Exists(backup))
        {
            string pending = Path.Combine(directory, Path.GetRandomFileName());
            bool cleanup = false;
            try
            {
                await using (var output = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    81920, FileOptions.Asynchronous))
                {
                    cleanup = true;
                    original.Position = 0;
                    await original.CopyToAsync(output, token).ConfigureAwait(false);
                    output.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(pending, backup, false);
                cleanup = false;
            }
            finally
            {
                if (cleanup)
                    File.Delete(pending);
            }
        }
        if ((File.GetAttributes(backup) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("迁移备份目标不是普通文件。");
        var existing = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (existing.Length != original.Length)
                throw new IOException("迁移备份长度与当前原件不一致。");
            original.Position = 0;
            const int chunk = 65536;
            var buffer = ArrayPool<byte>.Shared.Rent(chunk * 2);
            try
            {
                int count;
                while ((count = await original.ReadAsync(buffer.AsMemory(0, chunk), token).ConfigureAwait(false)) != 0)
                {
                    await existing.ReadExactlyAsync(buffer.AsMemory(chunk, count), token).ConfigureAwait(false);
                    if (!buffer.AsSpan(0, count).SequenceEqual(buffer.AsSpan(chunk, count)))
                        throw new IOException("迁移备份与当前原件不一致。");
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, true);
            }
            return existing;
        }
        catch
        {
            await existing.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    #endregion
}
