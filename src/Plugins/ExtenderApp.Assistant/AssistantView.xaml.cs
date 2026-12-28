using ExtenderApp.History.Contracts;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using ExtenderApp.Agent;
using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Media.Contracts;
using ExtenderApp.Views;
using ExtenderApp.Torrents.Contracts;

namespace ExtenderApp.Assistant;

/// <summary>
/// 每次打开页面重新确认服务和凭据，离页即结束网络请求。
/// </summary>
internal partial class AssistantView : ExtenderAppView, IDisposable
{
    /// <summary>
    /// 插件持有的普通对话。
    /// </summary>
    private readonly AssistantSession _session;

    /// <summary>
    /// 当前对话，临时会话从不加入持久化集合。
    /// </summary>
    private Conversation _chat = new();

    /// <summary>
    /// 正在进行的发现或推理请求。
    /// </summary>
    private CancellationTokenSource? _request;

    /// <summary>
    /// 页面释放后丢弃尚未交付的结果。
    /// </summary>
    private bool _closed;

    /// <summary>
    /// 仅宿主为已验签助手提供的会话工厂。
    /// </summary>
    private readonly Func<CancellationToken, ICapabilityService>? _begin;

    /// <summary>
    /// 当前对话独占的权限生命周期。
    /// </summary>
    private CancellationTokenSource? _conversation;

    /// <summary>
    /// 本次对话的代理，结束时同时失效。
    /// </summary>
    private ICapabilityService? _tools;

    /// <summary>
    /// 临时对话即使中途关闭无痕也不转为可保存对话。
    /// </summary>
    private bool _temporary;

    /// <summary>
    /// 将已有资料绑定到页面，不自动执行发现或推理。
    /// </summary>
    /// <param name="session">助手插件会话。</param>
    /// <param name="begin">宿主确认助手身份后提供的会话入口。</param>
    public AssistantView(AssistantSession session, Func<CancellationToken, ICapabilityService>? begin = null)
    {
        _session = session;
        _begin = begin;
        InitializeComponent();
        Inspect.IsEnabled = OfferPlayback.IsEnabled = Playback.IsEnabled = begin != null;
        RestoreSelection();
        Keep.IsEnabled = !session.Private;
        Keep.IsChecked = Keep.IsEnabled;
        if (session.Private)
            Status.Text = "无痕模式。新问答不保存。";
        RefreshLists();
    }

    /// <summary>
    /// 仅恢复本会话或本机默认接收方，不继承上一个会话的临时凭据。
    /// </summary>
    private void RestoreSelection()
    {
        var selection = _chat.Selection ?? _session.DefaultModel;
        KeyBox.Clear();
        TaskModel.Clear();
        Endpoint.Text = selection?.Endpoint ?? "";
        Model.Text = selection?.ModelId ?? "";
        Limit.Text = (selection?.OutputLimit ?? 2048).ToString();
        Status.Text = selection == null ? "请指定模型服务和模型名称。" : "请核对服务和模型，密钥仅供本次使用。";
    }

    /// <summary>
    /// 用户主动请求本地汇总，由一个会话授权两个独立只读步骤。
    /// </summary>
    /// <param name="sender">技能入口。</param>
    /// <param name="e">点击事件。</param>
    private async void InspectLocal(object sender, RoutedEventArgs e)
    {
        if (_begin == null || _request != null || _closed)
            return;
        var session = _conversation ??= new CancellationTokenSource();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        _request = timeout;
        _session.Busy = true;
        Configuration.IsEnabled = Sidebar.IsEnabled = SendButton.IsEnabled = false;
        StopButton.IsEnabled = true;
        try
        {
            var service = _tools ??= _begin(session.Token);
            using var run = new AgentRun(2, 1, 2, TimeSpan.FromMinutes(2), timeout.Token);
            var summary = await run.InspectAsync((operation, token) => QueryLocalAsync(service, operation, token));
            if (!_closed)
                Status.Text = summary;
        }
        catch (OperationCanceledException)
        {
            Status.Text = "概况查询已取消或超时。";
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            Status.Text = "本机概况未完成，请核对插件和访问权限。";
        }
        finally
        {
            _request = null;
            _session.Busy = false;
            Configuration.IsEnabled = Sidebar.IsEnabled = SendButton.IsEnabled = true;
            StopButton.IsEnabled = false;
        }
    }

    /// <summary>
    /// 只返回状态摘要，不暴露文件路径和下载来源。
    /// </summary>
    /// <param name="service">当前对话经过授权的服务入口。</param>
    /// <param name="operation">声明步骤选定的只读操作。</param>
    /// <param name="token">本次预算对应的取消信号。</param>
    /// <returns>当前操作的最小摘要。</returns>
    private static async Task<string> QueryLocalAsync(ICapabilityService service, string operation, CancellationToken token)
    {
        if (operation == PluginPermissions.MediaStatus)
        {
            var result = await service.Get<IMediaPlayer>().GetStatusAsync(token);
            if (!result.IsSuccess)
                throw new InvalidOperationException(result.Message);
            return result.Value is { } info
                ? $"播放状态 {info.State}，位置 {TimeSpan.FromMilliseconds(info.PositionMilliseconds):g}" : "暂无播放会话。";
        }
        if (operation == "torrents.list")
        {
            var tasks = await service.Get<ITorrentService>().GetTasksAsync(token);
            if (!tasks.IsSuccess || tasks.Value == null)
                throw new InvalidOperationException(tasks.Message);
            return tasks.Value.Length == 0 ? "暂无下载任务。" :
                string.Join("，", tasks.Value.GroupBy(item => item.Status).Select(group => $"{group.Key} {group.Count()} 项"));
        }
        throw new UnauthorizedAccessException();
    }

    #region 会话与记忆

    /// <summary>
    /// 仅在本机展示指定类别的最近记录，查询结果不加入推理上下文。
    /// </summary>
    /// <param name="sender">携带查询类别的按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void ReadHistory(object sender, RoutedEventArgs e)
    {
        if (_begin == null || _closed || sender is not Button { Tag: string name } ||
            !Enum.TryParse<HistoryCategory>(name, out var category))
            return;
        var session = _conversation ??= new CancellationTokenSource();
        var token = session.Token;
        try
        {
            if ((_tools ??= _begin(token)) is not IHistoryQueryService history)
                throw new InvalidOperationException();
            var result = await history.QueryAsync(new HistoryQuery { Categories = [category], Limit = 10 }, token);
            token.ThrowIfCancellationRequested();
            if (!result.IsSuccess || result.Value is not { } page)
            {
                Status.Text = result.Message;
                return;
            }
            var items = page.Items.Select(item => $"{item.ActivityTime.LocalDateTime:g}   {item.DisplayName}");
            MessageBox.Show(page.Items.Count > 0 ? string.Join(Environment.NewLine, items) :
                page.IsComplete ? "该类别暂无记录。" : "未获得该类别的记录，请核对提供者和访问权限。",
                "本机最近活动");
        }
        catch (OperationCanceledException)
        {
            // 原会话已经结束。
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException)
        {
            Status.Text = "当前对话无法查询历史。";
        }
    }

    /// <summary>
    /// 通过共享强类型代理查询本地播放状态，结果仅呈现在当前页面。
    /// </summary>
    /// <param name="sender">状态查询按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void ReadPlayback(object sender, RoutedEventArgs e)
    {
        if (_begin == null)
            return;
        Playback.IsEnabled = false;
        var session = _conversation ??= new CancellationTokenSource();
        try
        {
            _tools ??= _begin(session.Token);
            var result = await _tools.Get<IMediaPlayer>().GetStatusAsync(session.Token);
            if (session.IsCancellationRequested)
                return;
            Status.Text = !result.IsSuccess ? result.Message : result.Value is { } info
                ? $"播放状态 {info.State}，位置 {TimeSpan.FromMilliseconds(info.PositionMilliseconds):g}" : "暂无播放会话。";
        }
        catch (OperationCanceledException)
        {
            // 对话结束，丢弃原会话回调。
        }
        catch (UnauthorizedAccessException)
        {
            Status.Text = "只有已通过官方签名校验的助手可调用工具。";
        }
        catch (InvalidOperationException error)
        {
            Status.Text = error.Message;
        }
        finally
        {
            Playback.IsEnabled = true;
        }
    }

    /// <summary>
    /// 切换对话时撤销会话许可，不恢复以往授权。
    /// </summary>
    private void EndConversation()
    {
        OfferPlayback.IsChecked = false;
        _conversation?.Cancel();
        _conversation?.Dispose();
        _conversation = null;
        _tools = null;
    }

    /// <summary>
    /// 更新本机记录和记忆，避免刷新时误选其他会话。
    /// </summary>
    private void RefreshLists()
    {
        Chats.ItemsSource = _session.Data.Conversations.ToArray();
        Chats.SelectedItem = _chat;
        Memories.ItemsSource = _session.Data.Memories.ToArray();
        DeleteChat.IsEnabled = Chats.SelectedItem != null;
    }

    /// <summary>
    /// 切换到新对话，不携带之前选择的上下文或记忆。
    /// </summary>
    /// <param name="sender">触发控件。</param>
    /// <param name="e">点击事件。</param>
    private void StartNew(object sender, RoutedEventArgs e)
    {
        EndConversation();
        _temporary = false;
        _chat = new();
        RestoreSelection();
        Chats.SelectedItem = null;
        Memories.SelectedItem = null;
        Note.Clear();
        UseNote.IsChecked = IncludeHistory.IsChecked = false;
        Prompt.Clear();
        Transcript.Clear();
        DeleteChat.IsEnabled = false;
    }

    /// <summary>
    /// 切换保存策略时分离当前上下文，防止临时对话写入普通记录。
    /// </summary>
    /// <param name="sender">保存选项。</param>
    /// <param name="e">点击事件。</param>
    private void ChangeSaving(object sender, RoutedEventArgs e) => StartNew(sender, e);

    /// <summary>
    /// 查看本地普通对话，不自动发送给当前接收方。
    /// </summary>
    /// <param name="sender">对话列表。</param>
    /// <param name="e">选择变化。</param>
    private void SelectChat(object sender, SelectionChangedEventArgs e)
    {
        if (Chats.SelectedItem is not Conversation chat)
            return;
        if (_chat != chat)
        {
            EndConversation();
            _temporary = false;
            Prompt.Clear();
            Memories.SelectedItem = null;
            Note.Clear();
            _chat = chat;
            RestoreSelection();
        }
        Transcript.Text = string.Join("\n\n", chat.Exchanges.Select(x => $"我\n{x.Question}\n\n助手\n{x.Answer}"));
        IncludeHistory.IsChecked = UseNote.IsChecked = false;
        DeleteChat.IsEnabled = true;
    }

    /// <summary>
    /// 删除对话前单独询问是否同时移除对应记忆，默认保留。
    /// </summary>
    /// <param name="sender">删除按钮。</param>
    /// <param name="e">点击事件。</param>
    private void Delete(object sender, RoutedEventArgs e)
    {
        if (Chats.SelectedItem is not Conversation chat ||
            MessageBox.Show("确定删除这段本机对话？", "删除对话", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (_session.Data.Memories.ContainsKey(chat.Id) && MessageBox.Show("一并删除这段对话的长期记忆？",
            "相关记忆", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            _session.Data.Memories.Remove(chat.Id);
        _session.Data.Conversations.Remove(chat);
        _session.Dirty = true;
        StartNew(sender, e);
        RefreshLists();
    }

    /// <summary>
    /// 展示用户保存的记忆，选中不等于批准外发。
    /// </summary>
    /// <param name="sender">记忆列表。</param>
    /// <param name="e">选择事件。</param>
    private void SelectMemory(object sender, SelectionChangedEventArgs e)
    {
        Note.Text = Memories.SelectedItem is KeyValuePair<Guid, string> item ? item.Value : "";
        UseNote.IsChecked = false;
    }

    /// <summary>
    /// 保存明确编辑的独立记忆，不自动提取对话内容。
    /// </summary>
    /// <param name="sender">保存按钮。</param>
    /// <param name="e">点击事件。</param>
    private void SaveMemory(object sender, RoutedEventArgs e)
    {
        if (_temporary || _session.Private || Keep.IsChecked != true || string.IsNullOrWhiteSpace(Note.Text))
        {
            Status.Text = "仅可在可写的普通对话中保存非空记忆。";
            return;
        }
        Guid id = Memories.SelectedItem is KeyValuePair<Guid, string> item ? item.Key : _chat.Id;
        if (MessageBox.Show("每段对话保留一条独立记忆，保存将替换原内容。请确认不包含密钥、审批许可或工具原始输出。",
            "确认保存记忆", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _session.Data.Memories[id] = Note.Text.Trim();
        _session.Dirty = true;
        RefreshLists();
        Status.Text = "记忆已确认，将在插件停止时保存。";
    }

    /// <summary>
    /// 删除选中记忆，保留原对话。
    /// </summary>
    /// <param name="sender">删除按钮。</param>
    /// <param name="e">点击事件。</param>
    private void DeleteMemory(object sender, RoutedEventArgs e)
    {
        if (Memories.SelectedItem is not KeyValuePair<Guid, string> item ||
            MessageBox.Show("删除选中的长期记忆？", "删除记忆", MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        _session.Data.Memories.Remove(item.Key);
        _session.Dirty = true;
        RefreshLists();
    }

    #endregion

    #region 模型接入

    /// <summary>
    /// 接收方变更时清除认证信息及旧模型选择。
    /// </summary>
    /// <param name="sender">服务地址。</param>
    /// <param name="e">编辑事件。</param>
    private void EndpointChanged(object sender, TextChangedEventArgs e)
    {
        if (Model == null)
            return;
        KeyBox.Clear();
        TaskModel?.Clear();
        Model.ItemsSource = null;
        Model.Text = "";
        IncludeHistory.IsChecked = UseNote.IsChecked = false;
    }

    /// <summary>
    /// 将经用户核对的接收方作为本机默认值，禁止随设置保存密钥。
    /// </summary>
    /// <param name="sender">保存按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void SaveDefault(object sender, RoutedEventArgs e)
    {
        var settings = new ModelSettingsData
        {
            Endpoint = Endpoint.Text.Trim().TrimEnd('/') + "/",
            ModelId = Model.Text.Trim(),
            OutputLimit = int.TryParse(Limit.Text, out var value) ? value : 0
        };
        if (!ModelSettingsData.IsValid(settings))
        {
            Status.Text = "请核对地址、模型名和单次输出上限。";
            return;
        }
        Configuration.IsEnabled = SendButton.IsEnabled = false;
        try
        {
            var saved = await _session.SetDefaultAsync(settings, CancellationToken.None);
            Status.Text = saved.IsSuccess ? "默认模型已保存，未保存密钥。" : saved.Message;
        }
        finally
        {
            Configuration.IsEnabled = SendButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 仅在用户明确要求时发现模型。
    /// </summary>
    /// <param name="sender">查询按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void Discover(object sender, RoutedEventArgs e) => await RequestAsync(true);

    /// <summary>
    /// 提交本次输入。
    /// </summary>
    /// <param name="sender">发送按钮。</param>
    /// <param name="e">点击事件。</param>
    private async void Send(object sender, RoutedEventArgs e) => await RequestAsync(false);

    /// <summary>
    /// 在本机核准一次查询，向用户展示发往原模型的全部结果，拒绝后不继续推理。
    /// </summary>
    /// <param name="model">本轮固定的接收服务和模型。</param>
    /// <param name="token">本轮有效时间与取消信号。</param>
    /// <param name="run">当前任务的共享预算。</param>
    /// <returns>仅含状态和位置的摘要，未获准时为空。</returns>
    private async Task<string?> ApprovePlaybackAsync(ModelInfo model, CancellationToken token, AgentRun run)
    {
        if (_begin == null || MessageBox.Show($"{model.Id} 请求查询本机播放状态。允许查询一次？",
            "工具申请", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            Status.Text = "已停止，未读取播放状态。";
            return null;
        }
        token.ThrowIfCancellationRequested();
        var session = _conversation ??= new CancellationTokenSource();
        var service = _tools ??= _begin(session.Token);
        var report = await run.QueryAsync(PluginPermissions.MediaStatus,
            (operation, ct) => QueryLocalAsync(service, operation, ct));
        token.ThrowIfCancellationRequested();
        if (MessageBox.Show($"接收方为 {model.Endpoint}，模型为 {model.Id}。\n{report}\n发送该摘要和本轮上下文以继续回答？",
            "确认发送", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            Status.Text = "查询结果未发送。";
            return null;
        }
        token.ThrowIfCancellationRequested();
        return report;
    }

    /// <summary>
    /// 对每次请求限定接收方、时间和输出长度，不重试或转交其他供应商。
    /// </summary>
    /// <param name="discover">是否仅查询模型目录。</param>
    /// <returns>本次网络操作和界面更新任务。</returns>
    private async Task RequestAsync(bool discover)
    {
        if (_request != null || _closed)
            return;
        if (!Uri.TryCreate(Endpoint.Text.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var endpoint) ||
            !discover && (string.IsNullOrWhiteSpace(Model.Text) || string.IsNullOrWhiteSpace(Prompt.Text)))
        {
            Status.Text = "请先指定服务地址，发送前还需选择模型并输入问题。";
            return;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        _request = timeout;
        _session.Busy = true;
        Configuration.IsEnabled = RunOptions.IsEnabled = SendButton.IsEnabled = Prompt.IsEnabled = Sidebar.IsEnabled = false;
        StopButton.IsEnabled = true;
        try
        {
            using var provider = new CompatibleProvider(endpoint, KeyBox.Password);
            if (discover)
            {
                Status.Text = "正在查询模型…";
                var models = await provider.DiscoverAsync(timeout.Token);
                if (_closed)
                    return;
                var selected = ModelInfo.Select(null, new(endpoint, Model.Text.Trim()), null, models);
                Model.ItemsSource = models.Select(item => item.Id).ToArray();
                Model.Text = selected?.Id ?? "";
                Status.Text = $"发现 {models.Count} 个模型，请选择要使用的模型。";
                return;
            }

            if (!int.TryParse(Limit.Text, out var outputLimit) || outputLimit <= 0)
            {
                Status.Text = "请填写正整数输出上限。";
                return;
            }
            string question = Prompt.Text.Trim();
            if (!long.TryParse(Budget.Text, out var budget) || budget < outputLimit)
            {
                Status.Text = "令牌预算须至少覆盖单次输出上限。";
                return;
            }
            var selection = new ModelSettingsData { Endpoint = endpoint.AbsoluteUri, ModelId = Model.Text.Trim(), OutputLimit = outputLimit };
            if (!ModelSettingsData.IsValid(selection) || TaskModel.Text.Any(char.IsControl))
            {
                Status.Text = "请核对服务地址及模型名称。";
                return;
            }
            var modelId = string.IsNullOrWhiteSpace(TaskModel.Text) ? selection.ModelId : TaskModel.Text.Trim();
            var model = new ModelInfo(endpoint, modelId, Tools: _begin != null && OfferPlayback.IsChecked == true);
            OfferPlayback.IsChecked = false;
            bool include = IncludeHistory.IsChecked == true && _chat.Exchanges.Count != 0;
            bool note = UseNote.IsChecked == true && Memories.SelectedItem is KeyValuePair<Guid, string> memory &&
                memory.Value == Note.Text;
            if (UseNote.IsChecked == true && !note)
            {
                Status.Text = "只能发送已确认且内容未变的记忆。";
                return;
            }
            if ((include || note) && MessageBox.Show(
                $"接收方为 {endpoint}，模型为 {model.Id}。\n附带 { (include ? _chat.Exchanges.Count : 0) } 轮历史和 { (note ? 1 : 0) } 条记忆，是否发送？",
                "确认本次上下文", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            bool save = !_temporary && Keep.IsChecked == true && !_session.Private;
            var context = new List<(bool User, string Text)>();
            if (include)
                foreach (var exchange in _chat.Exchanges)
                {
                    context.Add((true, exchange.Question));
                    context.Add((false, exchange.Answer));
                }
            context.Add((true, note ? $"用户提供的背景资料\n{Note.Text}\n\n{question}" : question));
            IncludeHistory.IsChecked = UseNote.IsChecked = false;
            Status.Text = "正在等待回答…";
            Transcript.AppendText($"\n\n我\n{question}\n\n助手\n");
            var answer = new StringBuilder();
            long? tokens;
            TaskModel.Clear();
            using var run = new AgentRun(3, budget, 1, TimeSpan.FromMinutes(2), timeout.Token);
            var options = new ModelOptions(outputLimit, Tool: model.Tools
                ? ToolSchema.Find(ExtenderApp.Media.Contracts.Generated.PluginBindings.Register, PluginPermissions.MediaStatus)
                : null);
            while (true)
            {
                string? call = null;
                long? usage = null;
                await foreach (var part in run.ChatAsync(provider, model, context, options))
                {
                    if (_closed)
                        return;
                    usage = part.Tokens ?? usage;
                    call = part.CallId ?? call;
                    answer.Append(part.Text);
                    Transcript.AppendText(part.Text);
                    Transcript.ScrollToEnd();
                }
                tokens = run.Usage.Single().Tokens;
                if (call == null)
                    break;
                timeout.Token.ThrowIfCancellationRequested();
                if (usage == null)
                {
                    if (MessageBox.Show("本次用量未知，继续可能超过预算。是否继续本次查询和推理？",
                        "令牌预算", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        Status.Text = "用量未知，本轮已暂停。";
                        return;
                    }
                    run.ContinueWithUnknownUsage();
                }
                var report = await ApprovePlaybackAsync(model, timeout.Token, run);
                if (report == null)
                    return;
                options = options with { Reply = (call, answer.ToString(), report) };
                answer.Clear();
                Transcript.AppendText("\n\n已确认播放摘要，正在请求回答。\n");
            }
            if (_closed || answer.Length == 0)
                throw new InvalidDataException("模型没有返回文本。");
            _temporary |= !save || _session.Private;
            if (_temporary && _session.Data.Conversations.Contains(_chat))
            {
                EndConversation();
                _chat = new();
                Chats.SelectedItem = null;
                Transcript.Text = $"我\n{question}\n\n助手\n{answer}";
            }
            if (_closed || timeout.IsCancellationRequested)
                return;
            _chat.Selection = selection;
            _chat.Exchanges.Add(new Exchange { Question = question, Answer = answer.ToString() });
            if (!_temporary)
            {
                if (!_session.Data.Conversations.Contains(_chat))
                    _session.Data.Conversations.Add(_chat);
                _session.Dirty = true;
                RefreshLists();
            }
            Prompt.Clear();
            Status.Text = $"{model.Id}，费用未知，" + (tokens is null ? "令牌用量未知" : $"使用 {tokens} 个令牌") +
                (!_temporary ? "，本次对话将在插件停止时保存。" : "，本轮未保存。");
        }
        catch (OperationCanceledException)
        {
            Status.Text = "本次请求已取消或超时，未自动重发。";
        }
        catch (UnauthorizedAccessException)
        {
            Status.Text = "助手未获得工具访问许可。";
        }
        catch (InvalidOperationException)
        {
            Status.Text = "本轮未完成，请检查剩余令牌预算、模型能力及工具权限。";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException
            or System.Text.Json.JsonException or FormatException or ArgumentException or KeyNotFoundException)
        {
            Status.Text = "当前模型或服务不可用，请检查地址、密钥和模型名称，或手动选择其他模型。";
        }
        finally
        {
            _request = null;
            _session.Busy = false;
            Configuration.IsEnabled = RunOptions.IsEnabled = SendButton.IsEnabled = Prompt.IsEnabled = Sidebar.IsEnabled = true;
            StopButton.IsEnabled = false;
        }
    }

    /// <summary>
    /// 仅中断本次模型请求。
    /// </summary>
    /// <param name="sender">停止按钮。</param>
    /// <param name="e">点击事件。</param>
    private void Cancel(object sender, RoutedEventArgs e) => _request?.Cancel();

    /// <summary>
    /// 离页时取消活动请求并清除页面临时信息。
    /// </summary>
    public void Dispose()
    {
        _closed = true;
        EndConversation();
        _request?.Cancel();
        KeyBox.Clear();
        Prompt.Clear();
        Transcript.Clear();
        Note.Clear();
    }

    #endregion
}
