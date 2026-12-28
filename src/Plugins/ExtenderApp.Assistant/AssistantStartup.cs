using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Plugin.Contracts.Views;
using ExtenderApp.Serialization.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace ExtenderApp.Assistant;

/// <summary>
/// 按需装配助手，不在启动阶段连接任何模型服务。
/// </summary>
internal sealed class AssistantStartup : IPlugin, IPluginView, IPluginBackup
{
    /// <summary>
    /// 对话及记忆需用户单独选择备份。
    /// </summary>
    /// <param name="registry">助手资料声明入口。</param>
    public void ConfigureBackup(IBackupRegistry registry)
    {
        registry.Add<ModelSettingsData>("默认模型和单次输出上限");
        registry.Add<AssistantData>("普通对话和已确认记忆");
    }

    public Type StartType => typeof(AssistantView);

    /// <summary>
    /// 对话资料归插件，临时密钥和网络请求归页面。
    /// </summary>
    /// <param name="services">插件作用域服务。</param>
    public void AddService(IServiceCollection services)
    {
        services.AddSingleton<AssistantSession>();
        services.AddSingleton<IPluginLifecycle>(provider => provider.GetRequiredService<AssistantSession>());
        services.AddSingleton<IPluginExitGuard>(provider => provider.GetRequiredService<AssistantSession>());
        services.AddTransient<AssistantView>();
    }
}

/// <summary>
/// 本端普通对话与明确确认的长期记忆，二者独立删除。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class AssistantData : IDataRoot
{
    public static string Purpose => "conversations";

    /// <summary>
    /// 核验普通对话与长期记忆内容。
    /// </summary>
    /// <returns>可以安全保存时返回真。</returns>
    public bool IsValidForStorage() => IsValid(this);

    /// <summary>
    /// 读取与恢复使用相同的记录完整性规则。
    /// </summary>
    /// <param name="data">待检查的对话资料。</param>
    /// <returns>集合、标识和文本有效时返回真。</returns>
    internal static bool IsValid(AssistantData data) =>
        data is { Conversations: not null, Memories: not null } &&
        data.Conversations.TrueForAll(chat => chat != null && chat.Id != Guid.Empty && chat.Exchanges != null &&
            (chat.Selection == null || ModelSettingsData.IsValid(chat.Selection)) &&
            chat.Exchanges.TrueForAll(item => item != null && item.Question != null && item.Answer != null)) &&
        data.Conversations.DistinctBy(item => item.Id).Count() == data.Conversations.Count &&
        data.Memories.All(item => item.Key != Guid.Empty && !string.IsNullOrWhiteSpace(item.Value));

    [BinaryMember(1, IsRequired = true)]
    public List<Conversation> Conversations { get; set; } = [];

    [BinaryMember(2, IsRequired = true)]
    public Dictionary<Guid, string> Memories { get; set; } = [];
}

/// <summary>
/// 单次对话，接收方变更后必须重新确认上下文发送范围。
/// </summary>
[BinaryObject]
internal sealed class Conversation
{
    [BinaryMember(1, IsRequired = true)]
    public Guid Id { get; set; } = Guid.NewGuid();

    [BinaryMember(2, IsRequired = true)]
    public List<Exchange> Exchanges { get; set; } = [];

    [BinaryMember(3)]
    public ModelSettingsData? Selection { get; set; }

    public string Title => Exchanges.Count == 0 ? "新对话" : Exchanges[0].Question[..Math.Min(36, Exchanges[0].Question.Length)];
}

/// <summary>
/// 已完整返回的一轮文本问答，不记录凭据、授权或原始工具响应。
/// </summary>
[BinaryObject]
internal sealed class Exchange
{
    [BinaryMember(1, IsRequired = true)]
    public string Question { get; set; } = "";

    [BinaryMember(2, IsRequired = true)]
    public string Answer { get; set; } = "";
}

/// <summary>
/// 维护助手资料和本次运行的提交状态，退出失败时保留待提交内容。
/// </summary>
/// <param name="storage">助手独占资料入口。</param>
/// <param name="privacy">宿主当前的无痕选择。</param>
internal sealed class AssistantSession(IPluginDataStorage storage, IPrivacyContext privacy)
    : IPluginLifecycle, IPluginExitGuard
{
    internal AssistantData Data { get; private set; } = new();
    internal ModelSettingsData? DefaultModel { get; private set; }
    internal bool Private => privacy.IsPrivateMode;
    internal bool Dirty { get; set; }
    internal bool Busy { get; set; }

    /// <summary>
    /// 仅明确不存在时使用新资料。已有资料读取失败时保留原件。
    /// </summary>
    /// <param name="cancellationToken">启动取消信号。</param>
    /// <returns>读取任务。</returns>
    public async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        var settings = await storage.LoadAsync<ModelSettingsData>(ModelSettingsData.Purpose, cancellationToken);
        if (settings.IsSuccess && settings.Value != null && ModelSettingsData.IsValid(settings.Value))
            DefaultModel = settings.Value;
        else if (settings.ErrorCode != StorageErrorCodes.StorageNotFound)
            throw new InvalidOperationException("默认模型设置无法读取，已保留原件。");

        var read = await storage.LoadAsync<AssistantData>(AssistantData.Purpose, cancellationToken);
        if (!read.IsSuccess)
        {
            if (read.ErrorCode == StorageErrorCodes.StorageNotFound)
                return;
            throw new InvalidOperationException(read.Message);
        }
        if (read.Value is not { } data || !AssistantData.IsValid(data))
            throw new InvalidOperationException("助手资料内容无效，已保留原件。");
        Data = data;
    }

    /// <summary>
    /// 用户确认后写入默认选择，失败不更换原有设置。
    /// </summary>
    /// <param name="settings">已验证的非敏感模型设置。</param>
    /// <param name="token">提交前取消信号。</param>
    /// <returns>保存结果。</returns>
    internal async ValueTask<Result> SetDefaultAsync(ModelSettingsData settings, CancellationToken token)
    {
        var result = await storage.SaveAsync(ModelSettingsData.Purpose, settings, token);
        if (result.IsSuccess)
            DefaultModel = settings;
        return result;
    }

    /// <summary>
    /// 汇报活动推理和已完成但未落盘的对话。
    /// </summary>
    /// <param name="cancellationToken">退出检查取消信号。</param>
    /// <returns>需要用户确认的退出影响。</returns>
    public ValueTask<PluginExitCheckResult> CheckExitAsync(CancellationToken cancellationToken) =>
        ValueTask.FromResult(new PluginExitCheckResult(Busy ? "正在等待模型回答" : null,
            Dirty ? "退出前将保存普通对话和已确认记忆" : null, Busy ? "未完成的回答会被取消" : null));

    /// <summary>
    /// 保存用户选择保留的对话和记忆，失败时交由宿主重试。
    /// </summary>
    /// <param name="cancellationToken">本次保存取消信号。</param>
    /// <returns>实际提交结果。</returns>
    public async ValueTask StopAsync(CancellationToken cancellationToken)
    {
        if (!Dirty)
            return;
        var saved = await storage.SaveAsync(AssistantData.Purpose, Data, cancellationToken);
        if (!saved.IsSuccess)
            throw new InvalidOperationException(saved.Message);
        Dirty = false;
    }
}
