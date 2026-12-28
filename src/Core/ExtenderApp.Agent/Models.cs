using System.Text;
using ExtenderApp.Plugin.Contracts;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExtenderApp.Agent;

/// <summary>
/// 由具体服务地址和模型名称标识接收方，未声明的能力不主动启用。
/// </summary>
/// <param name="Endpoint">兼容服务的基础地址。</param>
/// <param name="Id">供应商模型名称。</param>
/// <param name="ContextLength">已声明的上下文长度，未知时为空。</param>
/// <param name="Tools">是否支持工具请求。</param>
/// <param name="Images">是否支持图片输入。</param>
/// <param name="StructuredOutput">是否支持结构化输出。</param>
public sealed record ModelInfo(Uri Endpoint, string Id, int? ContextLength = null,
    bool Tools = false, bool Images = false, bool StructuredOutput = false)
{
    /// <summary>
    /// 按任务、对话、全局选择的顺序解析模型，明确选择不可用时暂停。
    /// </summary>
    /// <param name="task">任务指定的模型。</param>
    /// <param name="conversation">当前对话模型。</param>
    /// <param name="defaultModel">默认模型。</param>
    /// <param name="available">当前接收方实际可用的模型。</param>
    /// <returns>匹配的模型，未配置或不可用时为空。</returns>
    public static ModelInfo? Select(ModelInfo? task, ModelInfo? conversation, ModelInfo? defaultModel,
        IEnumerable<ModelInfo> available)
    {
        var selected = task ?? conversation ?? defaultModel;
        return selected == null ? null : available.FirstOrDefault(model =>
            model.Endpoint == selected.Endpoint && model.Id == selected.Id);
    }
}

/// <summary>
/// 单次推理限制，温度未指定时沿用模型默认值。
/// </summary>
/// <param name="OutputLimit">本次最大输出令牌数。</param>
/// <param name="Temperature">供应商支持的采样温度。</param>
/// <param name="Tool">本次明确允许模型申请的无参查询。</param>
/// <param name="Reply">用户已批准返回给原模型的查询结果。</param>
public sealed record ModelOptions(int OutputLimit, double? Temperature = null,
    PluginCapabilityInfo? Tool = null, (string Id, string Text, string Result)? Reply = null);

/// <summary>
/// 仅通过明确选定的供应商发现模型和创建对话入口。
/// </summary>
public interface IModelProvider
{
    /// <summary>
    /// 查询此服务提供的模型。
    /// </summary>
    /// <param name="token">取消本次查询。</param>
    /// <returns>提供者返回的模型列表。</returns>
    Task<IReadOnlyList<ModelInfo>> DiscoverAsync(CancellationToken token);

    /// <summary>
    /// 将对话限定到当前服务的指定模型。
    /// </summary>
    /// <param name="model">已由用户选择的模型。</param>
    /// <returns>当前接收方的推理入口。</returns>
    IChatModel Open(ModelInfo model);
}

/// <summary>
/// 仅处理已获准发送的上下文，不执行模型输出中的指令。
/// </summary>
public interface IChatModel
{
    /// <summary>
    /// 请求一轮文本推理，按到达顺序交付增量。
    /// </summary>
    /// <param name="context">已经核准接收方的对话文本。</param>
    /// <param name="options">推理选项。</param>
    /// <param name="token">取消此次网络请求。</param>
    /// <returns>文本片段、可用的累计用量和完整校验后的工具请求编号。</returns>
    IAsyncEnumerable<(string Text, long? Tokens, string? CallId)> ChatAsync(IEnumerable<(bool User, string Text)> context,
        ModelOptions options, CancellationToken token);
}

/// <summary>
/// 使用用户选定的兼容接口，禁用重定向及跨请求的 Cookie。
/// </summary>
public sealed class CompatibleProvider : IModelProvider, IDisposable
{
    /// <summary>
    /// 仅当前提供者会话持有凭据。
    /// </summary>
    private readonly HttpClient _client;

    /// <summary>
    /// 校验接收方，限制为不带用户信息的 HTTPS 或本机回环服务。
    /// </summary>
    /// <param name="endpoint">服务地址。</param>
    /// <returns>地址可用时返回真。</returns>
    public static bool IsSupported(Uri endpoint) => endpoint.IsAbsoluteUri && endpoint.Host.Length != 0 &&
        (endpoint.Scheme == "https" || endpoint.Scheme == "http" && endpoint.IsLoopback) &&
        endpoint.UserInfo.Length == 0 && endpoint.Query.Length == 0 && endpoint.Fragment.Length == 0;

    /// <summary>
    /// 校验基础地址，只有回环地址允许使用明文 HTTP。
    /// </summary>
    /// <param name="endpoint">不带凭据、查询参数或片段的服务根地址。</param>
    /// <param name="key">当前服务专用的临时密钥。</param>
    public CompatibleProvider(Uri endpoint, string key)
    {
        if (!IsSupported(endpoint))
            throw new ArgumentException("请使用 HTTPS 或本机回环地址，地址不能包含凭据和查询参数。");

        _client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(endpoint.AbsoluteUri.TrimEnd('/') + "/"),
            MaxResponseContentBufferSize = 4 * 1024 * 1024
        };
        if (!string.IsNullOrWhiteSpace(key))
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    /// <summary>
    /// 在用户请求时读取兼容服务的模型目录，不推测模型能力。
    /// </summary>
    /// <param name="token">本次发现的取消信号。</param>
    /// <returns>服务声明的模型。</returns>
    public async Task<IReadOnlyList<ModelInfo>> DiscoverAsync(CancellationToken token)
    {
        using var response = await _client.GetAsync("models", token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        return json.RootElement.GetProperty("data").EnumerateArray()
            .Select(item => item.GetProperty("id").GetString()).OfType<string>()
            .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal)
            .Select(id => new ModelInfo(_client.BaseAddress!, id)).ToArray();
    }

    /// <summary>
    /// 核对接收方，禁止将当前密钥转交其他模型服务。
    /// </summary>
    /// <param name="model">本次使用的模型。</param>
    /// <returns>可流式收取结果的模型。</returns>
    public IChatModel Open(ModelInfo model) =>
        model.Endpoint == _client.BaseAddress && !string.IsNullOrWhiteSpace(model.Id)
            ? new ChatModel(_client, model)
            : throw new InvalidOperationException("请重新选择当前服务的模型。");

    /// <summary>
    /// 释放本次认证的连接资源。
    /// </summary>
    public void Dispose() => _client.Dispose();

    /// <summary>
    /// 在固定接收方执行一次流式推理。
    /// </summary>
    /// <param name="client">带有当前服务认证信息的连接。</param>
    /// <param name="model">明确指定的模型。</param>
    private sealed class ChatModel(HttpClient client, ModelInfo model) : IChatModel
    {
        /// <summary>
        /// 兼容接口的请求编码规则。
        /// </summary>
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        /// <summary>
        /// 收取文本增量，连接提前结束时不把部分结果当成完整回答。
        /// </summary>
        /// <param name="context">本次允许发送的文本。</param>
        /// <param name="options">推理输出限制。</param>
        /// <param name="token">取消信号。</param>
        /// <returns>文本、用量和通过校验的工具请求编号。</returns>
        public async IAsyncEnumerable<(string Text, long? Tokens, string? CallId)> ChatAsync(
            IEnumerable<(bool User, string Text)> context, ModelOptions options,
            [EnumeratorCancellation] CancellationToken token)
        {
            if (options.OutputLimit <= 0 || options.OutputLimit >= model.ContextLength)
                throw new ArgumentOutOfRangeException(nameof(options));
            if (options.Tool != null && (!model.Tools || options.Tool.Parameters.Length != 0))
                throw new InvalidOperationException("本次模型未启用无参查询。");
            var name = options.Tool?.Id.Replace('.', '_');
            var messages = context.Select(item => (object)new
                { role = item.User ? "user" : "assistant", content = item.Text }).ToList();
            if (options.Reply is { } reply)
            {
                if (name == null)
                    throw new InvalidOperationException("工具回复缺少原始操作。");
                messages.Add(new
                {
                    role = "assistant", content = reply.Text,
                    tool_calls = new[] { new { id = reply.Id, type = "function", function = new { name, arguments = "{}" } } }
                });
                messages.Add(new { role = "tool", tool_call_id = reply.Id, content = reply.Result });
            }
            bool allowCall = options.Tool != null && options.Reply == null;
            bool openAI = model.Endpoint.Host == "api.openai.com";
            using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
            {
                Content = JsonContent.Create(new
                {
                    model = model.Id,
                    messages,
                    tools = !allowCall ? null : new[] { new { type = "function",
                        function = new { name, parameters = ToolSchema.Input(options.Tool!) } } },
                    stream = true,
                    stream_options = openAI ? new { include_usage = true } : null,
                    max_completion_tokens = openAI ? (int?)options.OutputLimit : null,
                    max_tokens = openAI ? null : (int?)options.OutputLimit,
                    temperature = options.Temperature
                }, options: JsonOptions)
            };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false));
            bool finished = false;
            string? callId = null;
            string? functionName = null;
            StringBuilder? arguments = null;
            while (await reader.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (!line.StartsWith("data:", StringComparison.Ordinal))
                    continue;
                var data = line[5..].Trim();
                if (data == "[DONE]")
                    break;
                using var json = JsonDocument.Parse(data);
                var root = json.RootElement;
                if (root.TryGetProperty("error", out _))
                    throw new InvalidDataException("模型请求失败，请核对当前服务。");
                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                    usage.TryGetProperty("total_tokens", out var total) && total.TryGetInt64(out long count))
                    yield return ("", count, null);
                var choices = root.GetProperty("choices");
                if (choices.GetArrayLength() == 0)
                    continue;
                if (finished || choices.GetArrayLength() != 1)
                    throw new InvalidDataException("本轮只接受一个完整回答。");
                var choice = choices[0];
                if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object &&
                    delta.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String)
                    yield return (text.GetString()!, null, null);
                if (delta.ValueKind == JsonValueKind.Object && delta.TryGetProperty("tool_calls", out var calls)
                    && calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() != 0)
                {
                    if (!allowCall || finished || calls.GetArrayLength() != 1 || calls[0].GetProperty("index").GetInt32() != 0)
                        throw new InvalidDataException("仅允许申请一次已选工具。");
                    var call = calls[0];
                    if (call.TryGetProperty("type", out var kind) && kind.GetString() != "function")
                        throw new InvalidDataException("不支持该工具类型。");
                    if (call.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } value)
                    {
                        if (callId != null || value.Length > 256 || value.Any(char.IsControl))
                            throw new InvalidDataException("工具请求编号无效。");
                        callId = value;
                    }
                    var function = call.GetProperty("function");
                    if (function.TryGetProperty("name", out var toolName))
                        functionName += toolName.GetString();
                    if (function.TryGetProperty("arguments", out var fragment))
                        (arguments ??= new()).Append(fragment.GetString());
                    if (functionName?.Length > name!.Length || arguments?.Length > 256)
                        throw new InvalidDataException("工具参数超出本次授权。");
                }
                if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
                {
                    if (reason.GetString() == "tool_calls" && allowCall && !string.IsNullOrWhiteSpace(callId)
                        && functionName == name && arguments != null)
                    {
                        using var input = JsonDocument.Parse(arguments.ToString());
                        if (input.RootElement.ValueKind != JsonValueKind.Object || input.RootElement.EnumerateObject().Any())
                            throw new InvalidDataException("该查询不接受额外参数。");
                        finished = true;
                    }
                    else if (reason.GetString() == "stop" && callId == null && functionName == null && arguments == null)
                        finished = true;
                    else
                        throw new InvalidDataException("模型未正常完成请求。");
                }
            }
            if (!finished)
                throw new InvalidDataException("回答被截断或未正常完成。");
            if (callId != null)
                yield return ("", null, callId);
        }
    }
}
