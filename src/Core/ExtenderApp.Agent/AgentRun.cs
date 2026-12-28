using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Agent;

/// <summary>
/// 同一服务和模型的累计推理用量。缺失任一轮用量时，总量保持未知。
/// </summary>
/// <param name="Model">实际调用的模型。</param>
/// <param name="Calls">已发起的推理次数。</param>
/// <param name="Tokens">已结算的令牌总数，未知时为空。</param>
public sealed record ModelUsage(ModelInfo Model, int Calls, long? Tokens);

/// <summary>
/// 只读技能声明。每个步骤仅指定一个已公开操作和预期结果，不包含脚本或许可。
/// </summary>
/// <param name="AppliesTo">用户选择技能前可核对的适用条件。</param>
/// <param name="Steps">按汇总顺序列出的独立查询及其预期结果。</param>
public sealed record ReadOnlySkill(string AppliesTo, ImmutableArray<(string Operation, string Expected)> Steps)
{
    /// <summary>
    /// 本地概况仅需播放会话状态和下载任务列表。
    /// </summary>
    public static ReadOnlySkill Inspection { get; } = new("查看本机播放状态和下载任务概况",
    [
        (PluginPermissions.MediaStatus, "当前会话"),
        ("torrents.list", "下载任务概况")
    ]);
}

/// <summary>
/// 一次用户目标共用的推理和工具预算。切换模型、委派步骤都沿用该实例。
/// </summary>
public sealed class AgentRun : IDisposable
{
    /// <summary>
    /// 串行更新并发预留和实际消耗，不在锁内运行工具或模型。
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 原请求的取消信号与本次目标的总时限。
    /// </summary>
    private readonly CancellationTokenSource _lifetime;

    /// <summary>
    /// 仅用接收方和模型名称归并用量，避免能力标记变化导致重复分组。
    /// </summary>
    private readonly Dictionary<(Uri, string), ModelUsage> _usage = [];

    /// <summary>
    /// 未发起的调用额度。
    /// </summary>
    private int _calls;

    /// <summary>
    /// 扣除在途预留和已知消耗后的可用量。
    /// </summary>
    private long _tokens;

    /// <summary>
    /// 当前可并发的调用数。
    /// </summary>
    private int _slots;

    /// <summary>
    /// 供应商未报告用量，须由用户决定是否继续。
    /// </summary>
    private bool _awaitingDecision;

    /// <summary>
    /// 初始化本次请求的预算和时限。
    /// </summary>
    /// <param name="maxCalls">总调用次数，含委派的工具。</param>
    /// <param name="maxTokens">所有模型合计的令牌额度。</param>
    /// <param name="maxConcurrency">可同时执行的调用数。</param>
    /// <param name="duration">整个任务的最长运行时间。</param>
    /// <param name="token">原始调用者的取消信号。</param>
    public AgentRun(int maxCalls, long maxTokens, int maxConcurrency, TimeSpan duration, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxCalls);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTokens);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrency);
        if (duration.TotalMilliseconds is < 1 or > 4294967294)
            throw new ArgumentOutOfRangeException(nameof(duration));
        _calls = maxCalls;
        _tokens = maxTokens;
        _slots = maxConcurrency;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        _lifetime.CancelAfter(duration);
    }

    /// <summary>
    /// 按模型获取已结算的用量。本端没有可信单价，金额未知。
    /// </summary>
    public IReadOnlyList<ModelUsage> Usage
    {
        get
        {
            lock (_gate)
                return _usage.Values.ToArray();
        }
    }

    /// <summary>
    /// 用户已接受用量未知的风险，仅解除当前暂停，不重置已知消耗或调用次数。
    /// </summary>
    public void ContinueWithUnknownUsage()
    {
        lock (_gate)
            _awaitingDecision = false;
    }

    #region 推理

    /// <summary>
    /// 在发起请求前预留额度。不能确定输入量时，独占剩余额度，返回后按供应商报告结算。
    /// </summary>
    /// <param name="provider">用户选定的服务。</param>
    /// <param name="model">本轮模型。</param>
    /// <param name="context">已确认可发送的上下文。</param>
    /// <param name="options">输出限制和可申请的操作。</param>
    /// <param name="reservedTokens">输入和输出合计预留数，未知时留空。</param>
    /// <param name="cancellationToken">单独中止本轮推理的信号。</param>
    /// <returns>模型返回的增量和工具申请。</returns>
    public async IAsyncEnumerable<(string Text, long? Tokens, string? CallId)> ChatAsync(
        IModelProvider provider, ModelInfo model, IEnumerable<(bool User, string Text)> context,
        ModelOptions options, long? reservedTokens = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.OutputLimit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        var chat = provider.Open(model);
        long reserved = Reserve(options.OutputLimit, reservedTokens);
        long? actual = null;
        bool completed = false;
        try
        {
            await foreach (var part in chat.ChatAsync(context, options, linked.Token).ConfigureAwait(false))
            {
                linked.Token.ThrowIfCancellationRequested();
                if (part.Tokens is long count)
                {
                    if (count < 0 || count < actual)
                        throw new InvalidDataException("模型返回的累计用量无效。");
                    actual = count;
                }
                yield return part;
            }
            completed = true;
        }
        finally
        {
            Settle(model, reserved, actual, completed);
        }
    }

    /// <summary>
    /// 核对总时限，原子扣减调用、并发和推理额度。
    /// </summary>
    /// <param name="outputLimit">推理最大输出量，工具调用传零。</param>
    /// <param name="requested">本轮总预留量，工具调用传零。</param>
    /// <returns>实际预留的令牌数。</returns>
    private long Reserve(int outputLimit, long? requested)
    {
        lock (_gate)
        {
            _lifetime.Token.ThrowIfCancellationRequested();
            if (_awaitingDecision)
                throw new InvalidOperationException("模型用量未知，需确认后才能继续。");
            long reserved = requested ?? _tokens;
            if (_calls == 0 || _tokens <= 0 || reserved < outputLimit || reserved > _tokens)
                throw new InvalidOperationException("本次任务调用次数或令牌预算不足。");
            if (_slots == 0)
                throw new InvalidOperationException("本次任务已达到并发上限。");
            _calls--;
            _slots--;
            _tokens -= reserved;
            return reserved;
        }
    }

    /// <summary>
    /// 归还预留并扣除实际消耗。中途停读只扣除已知下限，后续调用等待确认。
    /// </summary>
    /// <param name="model">实际接收请求的模型。</param>
    /// <param name="reserved">本轮预留量。</param>
    /// <param name="actual">最后一次收到的累计用量。</param>
    /// <param name="completed">是否完整读完本轮响应。</param>
    private void Settle(ModelInfo model, long reserved, long? actual, bool completed)
    {
        lock (_gate)
        {
            _slots++;
            decimal balance = (decimal)_tokens + reserved - actual.GetValueOrDefault();
            _tokens = (long)Math.Max(balance, long.MinValue);
            var key = (model.Endpoint, model.Id);
            if (!_usage.TryGetValue(key, out var prior))
                prior = new ModelUsage(model, 0, 0);
            long? total = completed && actual <= long.MaxValue - prior.Tokens ? prior.Tokens + actual : null;
            _usage[key] = new ModelUsage(model, prior.Calls + 1, total);
            _awaitingDecision |= !completed || actual == null;
        }
    }

    #endregion

    #region 技能和工具

    /// <summary>
    /// 按需读取内置概况技能，仅将各自的无参只读操作交给单层子任务。
    /// </summary>
    /// <param name="invoke">绑定原会话的调用入口，每次调用都须重新检查权限，失败时抛出异常。</param>
    /// <returns>按技能声明顺序核对并汇总的本地结果。</returns>
    public Task<string> InspectAsync(Func<string, CancellationToken, Task<string>> invoke) =>
        ExecuteAsync(ReadOnlySkill.Inspection, invoke);

    /// <summary>
    /// 先核对全部步骤，再按剩余并发额度委派。禁止技能声明自行添加写入或未经开放的操作。
    /// </summary>
    /// <param name="skill">用户明确选择的只读步骤。</param>
    /// <param name="invoke">按原始调用方身份逐次授权的调用入口。</param>
    /// <returns>按步骤顺序汇总的本地结果。</returns>
    public async Task<string> ExecuteAsync(ReadOnlySkill skill, Func<string, CancellationToken, Task<string>> invoke)
    {
        var steps = skill.Steps;
        if (string.IsNullOrWhiteSpace(skill.AppliesTo) || steps.IsDefaultOrEmpty ||
            steps.Any(step => !CanQuery(step.Operation) || string.IsNullOrWhiteSpace(step.Expected)) ||
            steps.DistinctBy(step => step.Operation).Count() != steps.Length)
            throw new InvalidOperationException("只读技能未声明适用条件、查询无效或存在重复步骤。");
        bool parallel;
        lock (_gate)
        {
            if (_calls < steps.Length)
                throw new InvalidOperationException("剩余调用次数不足以执行概况查询。");
            parallel = _slots >= steps.Length;
        }
        string[] results;
        if (parallel)
            results = await Task.WhenAll(steps.Select(step => QueryAsync(step.Operation, invoke)));
        else
        {
            results = new string[steps.Length];
            for (int index = 0; index < steps.Length; index++)
                results[index] = await QueryAsync(steps[index].Operation, invoke);
        }
        return string.Join(Environment.NewLine, steps.Select((step, index) => $"{step.Expected}：{results[index]}"));
    }

    /// <summary>
    /// 委派一个只读操作。执行方只接收该操作和取消信号，不能通过委派再创建子任务。
    /// </summary>
    /// <param name="operation">本次请求的能力标识。</param>
    /// <param name="invoke">使用原调用方身份并逐次授权的工具入口。</param>
    /// <returns>经业务调用方核对成功的展示文本。</returns>
    public async Task<string> QueryAsync(string operation, Func<string, CancellationToken, Task<string>> invoke)
    {
        if (!CanQuery(operation))
            throw new InvalidOperationException("该操作不属于本次只读查询范围。");
        var token = _lifetime.Token;
        Reserve(0, 0);
        try
        {
            var result = await invoke(operation, token);
            token.ThrowIfCancellationRequested();
            return !string.IsNullOrWhiteSpace(result) ? result : throw new InvalidDataException("工具未返回查询结果。");
        }
        finally
        {
            lock (_gate)
                _slots++;
        }
    }

    /// <summary>
    /// 由运行框架限定可委派操作，技能声明不能自行扩大范围。
    /// </summary>
    /// <param name="operation">所需的无参操作。</param>
    /// <returns>是否为本端已开放的只读查询。</returns>
    private static bool CanQuery(string operation) => operation is PluginPermissions.MediaStatus or "torrents.list";

    #endregion

    /// <summary>
    /// 结束本次目标的等待，不对已受理的业务任务发出撤销操作。
    /// </summary>
    public void Dispose()
    {
        if (!_lifetime.IsCancellationRequested)
            _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
