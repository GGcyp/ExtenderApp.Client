using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExtenderApp.Contracts;

namespace ExtenderApp;

/// <summary>
/// 在宿主入口线程持有用户资料互斥锁，通过当前用户专用的管道串行交接启动请求。
/// </summary>
internal sealed class SingleInstanceCoordinator : IDisposable
{
    #region 协议与实例状态

    /// <summary>
    /// 单帧 JSON 正文的最大字节数。
    /// </summary>
    private const int MaximumLength = 1024 * 1024;

    /// <summary>
    /// 次实例从连接到取得答复的总时限，主实例也以此限制单个连接。
    /// </summary>
    private const int TimeoutMilliseconds = 10_000;

    /// <summary>
    /// 管道两端均限制为当前用户并启用异步读写。
    /// </summary>
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    /// <summary>
    /// 仅接受交接协议声明的字段。
    /// </summary>
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>
    /// 由用户标识及资料根目录共同确定的管道名。
    /// </summary>
    private readonly string _pipeName;

    /// <summary>
    /// 跨 Windows 会话保护同一份用户资料的互斥锁。
    /// </summary>
    private readonly Mutex _mutex;

    /// <summary>
    /// 结束连接等待并通知正在处理的请求取消。
    /// </summary>
    private readonly CancellationTokenSource _stopping = new();

    /// <summary>
    /// 从开始监听到最后一次交接结束的任务。
    /// </summary>
    private Task? _listener;

    /// <summary>
    /// 标记入口线程是否已完成资源释放。
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// 当前进程是否取得资料使用权。
    /// </summary>
    public bool IsPrimary { get; }

    /// <summary>
    /// 在创建宿主容器和写入资料前尝试取得互斥锁，允许接管异常终止的实例。
    /// </summary>
    public SingleInstanceCoordinator()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        string sid = identity.User?.Value ?? throw new InvalidOperationException("无法确定当前 Windows 用户。");
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(UserDataDirectory.RootPath));
        byte[] key = Encoding.UTF8.GetBytes($"{sid}\n{root.ToUpperInvariant()}");
        _pipeName = "ExtenderApp." + Convert.ToHexString(SHA256.HashData(key));
        _mutex = new Mutex(false, @"Global\" + _pipeName);
        try
        {
            IsPrimary = _mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            IsPrimary = true;
        }
        catch
        {
            _mutex.Dispose();
            throw;
        }
    }

    #endregion

    #region 次实例交接

    /// <summary>
    /// 将启动请求发送给已有实例，连接、发送及接收共用一次超时。
    /// </summary>
    /// <param name="request">保留原始参数和工作目录的启动请求。</param>
    /// <returns>主实例返回的受理及处理结果。</returns>
    public async Task<StartupRequestResult> ForwardAsync(StartupRequest request)
    {
        if (IsPrimary)
            throw new InvalidOperationException("主实例不能向自身交接启动请求。");

        using var timeout = new CancellationTokenSource(TimeoutMilliseconds);
        using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, Options,
            TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(TimeoutMilliseconds, timeout.Token).ConfigureAwait(false);
            await WriteAsync(pipe, request, timeout.Token).ConfigureAwait(false);
            var result = await ReadAsync<StartupRequestResult>(pipe, timeout.Token).ConfigureAwait(false);
            if (result.Message is null || (!result.Accepted && result.Succeeded))
                throw new InvalidDataException("主实例返回了无效的交接结果。");
            return result;
        }
        catch (Exception exception) when (exception is TimeoutException or OperationCanceledException)
        {
            throw new TimeoutException("等待主实例交接启动请求超时，无法确定处理结果。", exception);
        }
    }

    #endregion

    #region 主实例监听

    /// <summary>
    /// 在入口线程建立管道，交由后台线程串行接收请求。
    /// </summary>
    /// <param name="handle">等待宿主就绪并在宿主内执行请求的回调。</param>
    public void StartListening(Func<StartupRequest, CancellationToken, Task<StartupRequestResult>> handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        if (!IsPrimary || _listener is not null || _stopping.IsCancellationRequested)
            throw new InvalidOperationException("当前实例不能启动交接监听。");

        CancellationToken stopping = _stopping.Token;
        var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, Options);
        _listener = Task.Run(() => ListenAsync(pipe, handle, stopping));
    }

    /// <summary>
    /// 每次只允许一个次实例连接，断开后复用同一管道。
    /// </summary>
    /// <param name="pipe">主实例持有的服务端管道。</param>
    /// <param name="handle">宿主的请求处理回调。</param>
    /// <param name="stopping">宿主退出信号。</param>
    /// <returns>监听结束时完成的任务。</returns>
    private static async Task ListenAsync(NamedPipeServerStream pipe,
        Func<StartupRequest, CancellationToken, Task<StartupRequestResult>> handle, CancellationToken stopping)
    {
        using (pipe)
        {
            while (!stopping.IsCancellationRequested)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested)
                {
                    break;
                }

                using var timeout = new CancellationTokenSource(TimeoutMilliseconds);
                using var pending = CancellationTokenSource.CreateLinkedTokenSource(stopping, timeout.Token);
                try
                {
                    StartupRequestResult result = await ReceiveAsync(pipe, handle, pending.Token).ConfigureAwait(false);
                    await WriteAsync(pipe, result, timeout.Token).ConfigureAwait(false);
                    // 等客户端读完答复并关闭连接，避免主动断开丢弃尚未读取的数据。
                    await pipe.ReadAsync(new byte[1], timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (pending.IsCancellationRequested)
                {
                    // 退出或连接已超时，关闭管道使对端明确感知交接中断。
                }
                catch (IOException)
                {
                    // 对端已断开，不能再发送结果，继续服务后续实例。
                }
                finally
                {
                    pipe.Disconnect();
                }
            }
        }
    }

    /// <summary>
    /// 校验外部请求的版本及路径基准，仅向宿主提交结构有效的参数。
    /// </summary>
    /// <param name="pipe">已连接的服务端管道。</param>
    /// <param name="handle">宿主的请求处理回调。</param>
    /// <param name="token">退出或单次连接超时信号。</param>
    /// <returns>交接结果或明确的拒绝原因。</returns>
    private static async Task<StartupRequestResult> ReceiveAsync(NamedPipeServerStream pipe,
        Func<StartupRequest, CancellationToken, Task<StartupRequestResult>> handle, CancellationToken token)
    {
        try
        {
            var request = await ReadAsync<StartupRequest>(pipe, token).ConfigureAwait(false);
            if (request.ProtocolVersion != StartupRequest.CurrentProtocolVersion)
                return new(false, false, "主实例不支持当前启动交接协议版本。");
            if (request.Arguments is null || request.Arguments.Any(argument => argument is null || argument.Contains('\0'))
                || string.IsNullOrEmpty(request.WorkingDirectory) || request.WorkingDirectory.Contains('\0')
                || !Path.IsPathFullyQualified(request.WorkingDirectory))
                return new(false, false, "启动参数或原始工作目录无效。");

            token.ThrowIfCancellationRequested();
            return await handle(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return new(false, false, "主实例正在退出或交接已超时。");
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            return new(false, false, "启动请求长度或格式无效。");
        }
        catch (Exception exception)
        {
            return new(false, false, $"主实例未能完成启动交接。{exception.Message}");
        }
    }

    #endregion

    #region 管道帧

    /// <summary>
    /// 按小端长度前缀读取一帧 UTF-8 JSON，在分配正文前限制长度。
    /// </summary>
    /// <typeparam name="T">交接协议的请求或结果类型。</typeparam>
    /// <param name="pipe">已连接的管道。</param>
    /// <param name="token">本次交接取消信号。</param>
    /// <returns>反序列化的请求或结果。</returns>
    private static async Task<T> ReadAsync<T>(PipeStream pipe, CancellationToken token) where T : class
    {
        byte[] header = new byte[sizeof(int)];
        await pipe.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaximumLength)
            throw new InvalidDataException("交接数据长度无效。");

        byte[] payload = new byte[length];
        await pipe.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload, JsonOptions) ?? throw new InvalidDataException("交接数据为空。");
    }

    /// <summary>
    /// 发送小端长度前缀及 UTF-8 JSON 正文。
    /// </summary>
    /// <typeparam name="T">交接协议的请求或结果类型。</typeparam>
    /// <param name="pipe">已连接的管道。</param>
    /// <param name="value">待发送的请求或结果。</param>
    /// <param name="token">本次交接取消信号。</param>
    /// <returns>数据写入管道时完成的任务。</returns>
    private static async Task WriteAsync<T>(PipeStream pipe, T value, CancellationToken token)
    {
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        if (payload.Length > MaximumLength)
            throw new InvalidDataException("交接数据超过 1 MiB。");

        byte[] header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await pipe.WriteAsync(header, token).ConfigureAwait(false);
        await pipe.WriteAsync(payload, token).ConfigureAwait(false);
    }

    #endregion

    #region 退出清理

    /// <summary>
    /// 停止接收新请求，等待当前交接收尾并保留资料互斥锁。
    /// </summary>
    /// <returns>管道监听结束时完成的任务。</returns>
    public Task StopListeningAsync()
    {
        _stopping.Cancel();
        return _listener ?? Task.CompletedTask;
    }

    /// <summary>
    /// 在宿主清理结束后由取得互斥锁的入口线程释放，异常退出时也通知监听结束。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try
        {
            _stopping.Cancel();
        }
        finally
        {
            _stopping.Dispose();
            if (IsPrimary)
                _mutex.ReleaseMutex();
            _mutex.Dispose();
        }
    }

    #endregion
}
