using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Text.Json;
using ExtenderApp.Agent;
using ExtenderApp.Contracts;
using ExtenderApp.Media.Contracts;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Mcp;

/// <summary>
/// 在已认证的本机流中收发按行分隔的 UTF-8 JSON-RPC 消息，每条连接只运行一项用户审批。
/// </summary>
internal static class McpProtocol
{
    /// <summary>
    /// 单条本机控制请求的字节上限。
    /// </summary>
    private const int MaxLine = 64 * 1024;

    /// <summary>
    /// 独立执行本次连接的初始化、工具发现和调用，等待审批期间继续处理取消及断线。
    /// </summary>
    /// <param name="stream">当前已认证连接。</param>
    /// <param name="query">只允许查询当前播放状态的宿主代理。</param>
    /// <param name="lifetime">连接结束时撤销的授权会话。</param>
    /// <returns>连接关闭且在途调用已结束的任务。</returns>
    internal static async Task RunAsync(Stream stream, Func<CancellationToken, ValueTask<Result<MediaSessionInfo?>>> query,
        CancellationTokenSource lifetime)
    {
        var operation = ToolSchema.Find(ExtenderApp.Media.Contracts.Generated.PluginBindings.Register, PluginPermissions.MediaStatus);
        if (operation.Parameters.Length != 0 || operation.Result == null)
            throw new InvalidOperationException("播放状态工具必须提供无参查询及返回结构。");
        var schema = ToolSchema.Input(operation);
        var token = lifetime.Token;
        var reader = PipeReader.Create(stream, new StreamPipeReaderOptions(leaveOpen: true));
        Task<object>? pending = null;
        CancellationTokenSource? request = null;
        JsonElement activeId = default;
        bool negotiated = false, ready = false;
        var incoming = ReadAsync(reader, token);
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (pending != null && await Task.WhenAny(incoming, pending) == pending)
                {
                    var response = await pending;
                    if (!request!.IsCancellationRequested)
                        await WriteAsync(stream, response, token);
                    request.Dispose();
                    request = null;
                    pending = null;
                    continue;
                }
                JsonDocument? document;
                try
                {
                    document = await incoming;
                }
                catch (JsonException)
                {
                    await WriteAsync(stream, Error(null, -32700, "JSON 格式无效。"), token);
                    incoming = ReadAsync(reader, token);
                    continue;
                }
                if (document == null)
                    break;
                using (document)
                {
                    var message = document.RootElement;
                    incoming = ReadAsync(reader, token);
                    if (message.ValueKind != JsonValueKind.Object || Text(message, "jsonrpc") != "2.0" ||
                        Text(message, "method") is not { } method)
                    {
                        await WriteAsync(stream, Error(null, -32600, "请求无效。"), token);
                        continue;
                    }
                    message.TryGetProperty("params", out var args);
                    if (!message.TryGetProperty("id", out var id))
                    {
                        if (method == "notifications/initialized" && negotiated)
                            ready = true;
                        else if (method == "notifications/cancelled" && request != null &&
                            args.ValueKind == JsonValueKind.Object && args.TryGetProperty("requestId", out var cancelled) &&
                            JsonElement.DeepEquals(cancelled, activeId))
                            await request.CancelAsync();
                        continue;
                    }
                    if (id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
                    {
                        await WriteAsync(stream, Error(null, -32600, "请求编号无效。"), token);
                        continue;
                    }
                    object reply;
                    if (method == "initialize" && !negotiated)
                    {
                        if (Text(args, "protocolVersion") is not { Length: > 0 } ||
                            !args.TryGetProperty("capabilities", out var capabilities) || capabilities.ValueKind != JsonValueKind.Object ||
                            !args.TryGetProperty("clientInfo", out var info) || Text(info, "name") is not { Length: > 0 } ||
                            Text(info, "version") is not { Length: > 0 })
                            reply = Error(id, -32602, "初始化参数不完整。");
                        else
                        {
                            negotiated = true;
                            reply = Success(id, new
                            {
                                protocolVersion = "2025-06-18",
                                capabilities = new { tools = new { listChanged = false } },
                                serverInfo = new { name = "ExtenderApp.Mcp", version = "1.0.0" }
                            });
                        }
                    }
                    else if (method == "ping")
                        reply = Success(id, new { });
                    else if (!ready)
                        reply = Error(id, -32600, "请先完成 MCP 初始化。");
                    else if (method == "tools/list")
                        reply = Success(id, new
                        {
                            tools = new[]
                            {
                                new
                                {
                                    name = operation.Id,
                                    description = "查询当前播放状态、位置和时长，不返回文件路径。",
                                    inputSchema = schema
                                }
                            }
                        });
                    else if (method != "tools/call")
                        reply = Error(id, -32601, "未开放该方法。");
                    else if (Text(args, "name") != operation.Id ||
                        args.TryGetProperty("arguments", out var values) &&
                        (values.ValueKind != JsonValueKind.Object || values.EnumerateObject().Any()))
                        reply = Error(id, -32602, "只支持无参数的 media.status。");
                    else if (pending != null)
                        reply = Error(id, -32000, "已有查询在执行。");
                    else
                    {
                        request = CancellationTokenSource.CreateLinkedTokenSource(token);
                        activeId = id.Clone();
                        pending = QueryAsync(query, activeId, request.Token);
                        continue;
                    }
                    await WriteAsync(stream, reply, token);
                }
            }
        }
        finally
        {
            await lifetime.CancelAsync();
            if (pending != null)
                await pending;
            request?.Dispose();
            try { (await incoming)?.Dispose(); }
            catch (Exception error) when (error is OperationCanceledException or IOException or JsonException) { }
            await reader.CompleteAsync();
        }
    }

    /// <summary>
    /// 仅输出允许的展示字段，避免泄露路径、内部异常或来源信息。
    /// </summary>
    /// <param name="query">宿主绑定的状态代理。</param>
    /// <param name="id">本次请求编号。</param>
    /// <param name="token">取消信号。</param>
    /// <returns>本次工具调用结果。</returns>
    private static async Task<object> QueryAsync(Func<CancellationToken, ValueTask<Result<MediaSessionInfo?>>> query,
        JsonElement id, CancellationToken token)
    {
        try
        {
            var result = await query(token);
            var status = result.Value;
            var text = !result.IsSuccess ? "未获授权或播放器不可用。" : status == null ? "暂无播放会话。" :
                JsonSerializer.Serialize(new
                {
                    state = status.State.ToString(),
                    positionMilliseconds = status.PositionMilliseconds,
                    durationMilliseconds = status.DurationMilliseconds
                });
            return Success(id, new { content = new[] { new { type = "text", text } }, isError = !result.IsSuccess });
        }
        catch (OperationCanceledException)
        {
            return Error(id, -32000, "状态查询已取消。");
        }
        catch (Exception)
        {
            return Error(id, -32603, "状态查询失败。");
        }
    }

    #region 消息读写

    /// <summary>
    /// 只接受完整单行消息，拒绝超限输入、重复字段和不完整的尾部数据。
    /// </summary>
    /// <param name="reader">当前连接的读取入口。</param>
    /// <param name="token">连接结束信号。</param>
    /// <returns>独立持有内容的消息，连接关闭时为空。</returns>
    private static async Task<JsonDocument?> ReadAsync(PipeReader reader, CancellationToken token)
    {
        while (true)
        {
            var read = await reader.ReadAsync(token);
            var buffer = read.Buffer;
            var newline = buffer.PositionOf((byte)'\n');
            var line = newline.HasValue ? buffer.Slice(0, newline.Value) : buffer;
            if (line.Length > MaxLine)
                throw new IOException("MCP 消息超出长度上限。");
            if (newline != null)
            {
                try
                {
                    return JsonDocument.Parse(line.ToArray(), new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 16 });
                }
                finally
                {
                    reader.AdvanceTo(buffer.GetPosition(1, newline.Value));
                }
            }
            reader.AdvanceTo(buffer.Start, buffer.End);
            if (read.IsCompleted)
                return null;
        }
    }

    /// <summary>
    /// 安全读取 JSON 对象中的字符串。
    /// </summary>
    /// <param name="value">待检查的对象。</param>
    /// <param name="name">属性名称。</param>
    /// <returns>字符串内容，缺失或类型不符时为空。</returns>
    private static string? Text(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) &&
        field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    /// <summary>
    /// 生成 JSON-RPC 成功响应。
    /// </summary>
    /// <param name="id">请求编号。</param>
    /// <param name="result">响应内容。</param>
    /// <returns>可序列化的响应。</returns>
    private static object Success(JsonElement id, object result) => new { jsonrpc = "2.0", id, result };

    /// <summary>
    /// 生成不含内部异常的错误响应。
    /// </summary>
    /// <param name="id">请求编号，无法识别时为空。</param>
    /// <param name="code">协议错误码。</param>
    /// <param name="message">面向客户端的简短说明。</param>
    /// <returns>可序列化的错误响应。</returns>
    private static object Error(JsonElement? id, int code, string message) =>
        new { jsonrpc = "2.0", id, error = new { code, message } };

    /// <summary>
    /// 本次连接只有一个写入者，每条响应以换行结束。
    /// </summary>
    /// <param name="stream">当前双向流。</param>
    /// <param name="message">待发送响应。</param>
    /// <param name="token">连接取消信号。</param>
    /// <returns>本条响应完成任务。</returns>
    private static async Task WriteAsync(Stream stream, object message, CancellationToken token)
    {
        await stream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(message), token);
        await stream.WriteAsync("\n"u8.ToArray(), token);
    }

    #endregion
}
