using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using ExtenderApp.History.Contracts;
using ExtenderApp.Plugin.Contracts;
using static ExtenderApp.Plugin.Contracts.PluginPermissions;

namespace ExtenderApp.Services;

/// <summary>
/// 从宿主共享的业务契约及本次实参确定全部授权目标。
/// </summary>
internal static class AuthorizationPolicy
{
    #region 授权请求

    /// <summary>
    /// 按登记的操作声明核对全部权限，拒绝未知资源映射、缺失资源及缺少详情的高风险操作。
    /// </summary>
    /// <param name="call">实际调用上下文。</param>
    /// <param name="operation">生成的操作声明。</param>
    /// <param name="read">读取当前实参中的授权资源。</param>
    /// <param name="details">宿主从实际请求提取的程序参数或外传接收方。</param>
    /// <returns>逐项确认的授权范围，无法确定时为空引用。</returns>
    internal static List<AuthorizationRequest>? Resolve(CallContext call, PluginCapabilityInfo operation,
        Func<PluginResourceInfo, object?> read, string? details)
    {
        if (operation.Id != call.CapabilityId)
            return null;
        var requests = ResolvePermissions(call, operation, read, details);
        if (requests == null || call.DirectCaller == call.OriginalCaller)
            return requests;

        int count = requests.Count;
        requests.EnsureCapacity(count * 2);
        for (int i = 0; i < count; i++)
            requests.Add(requests[i] with { Caller = call.DirectCaller, ForwardedFor = call.OriginalCaller });
        return requests;
    }

    /// <summary>
    /// 从本次实参提取原始主体需要的全部授权范围，直接调用方使用同一组实际目标。
    /// </summary>
    /// <param name="call">执行端绑定的调用身份。</param>
    /// <param name="operation">公开操作声明。</param>
    /// <param name="read">读取本次目标的生成委托。</param>
    /// <param name="details">启动参数或接收方。</param>
    /// <returns>必要权限及目标，无法核实时为空。</returns>
    private static List<AuthorizationRequest>? ResolvePermissions(CallContext call, PluginCapabilityInfo operation,
        Func<PluginResourceInfo, object?> read, string? details)
    {
        if (operation.Resources.Length == 0)
            return ResolveOperationOnly(call, operation);

        var requests = new List<AuthorizationRequest>(operation.Resources.Length);
        foreach (var mapping in operation.Resources)
        {
            object? value;
            try
            {
                value = read(mapping);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return null;
            }
            if (mapping.Permission is HistoryPolicyRead or HistoryPolicyWrite or HistoryClear &&
                (call.CallerType != CallerType.User || call.DirectCaller != call.OriginalCaller || mapping.Permission != operation.Id))
                return null;
            string type = mapping.ResourceType.ToString();
            if (!Matches(mapping.Permission, type))
                return null;
            var resource = ReadResource(mapping.ResourceType, value, call.TargetPluginId);
            if (resource == null)
                return null;
            if (mapping.Permission == PluginPermissions.HistoryQuery && !MatchesHistoryCategory(call.CapabilityId, value))
                return null;
            if (mapping.Permission is ProgramExecute or FileTransfer && string.IsNullOrWhiteSpace(details))
                return null;

            requests.Add(new AuthorizationRequest
            {
                Caller = call.OriginalCaller,
                SessionId = call.SessionId,
                TargetPluginId = call.TargetPluginId,
                CapabilityId = call.CapabilityId,
                Permission = mapping.Permission,
                ResourceType = type,
                Resource = resource,
                Details = FormatDetails(mapping.Permission, details),
                Risk = RiskOf(mapping.Permission)
            });
        }

        foreach (string permission in operation.Permissions)
        {
            if (requests.Any(item => item.Permission == permission))
                continue;
            if (permission is PluginPermissions.HistoryQuery or HistoryPolicyRead or HistoryPolicyWrite or HistoryClear)
                return null;
            // 纯操作与文件许可独立确认，长期操作决定不替代逐文件授权。
            if (!requests.Any(item => Matches(permission, item.ResourceType) ||
                (permission == MediaPlay && item.Permission == FileRead && item.ResourceType == nameof(ResourceType.File))))
                return null;
            if (permission is ProgramExecute or FileTransfer && string.IsNullOrWhiteSpace(details))
                return null;
            requests.Add(requests[0] with
            {
                Permission = permission,
                ResourceType = "Operation",
                Resource = call.CapabilityId,
                Details = FormatDetails(permission, details),
                Risk = RiskOf(permission)
            });
        }

        var required = RequiredPermission(call.CapabilityId);
        if (required != null && !requests.Any(item => item.Permission == required))
            return null;
        if (operation.Id == "torrents.add" &&
            (!requests.Any(item => item.Permission == FileRead && item.ResourceType == nameof(ResourceType.File)) ||
             !requests.Any(item => item.Permission == DownloadCreate && item.ResourceType == nameof(ResourceType.Directory)) ||
             !requests.Any(item => item.Permission == DownloadCreate && item.ResourceType == nameof(ResourceType.Task))))
            return null;
        return requests;
    }

    /// <summary>
    /// 为宿主登记的纯操作逐项生成确认请求，禁止省略必要的资源映射。
    /// </summary>
    /// <param name="call">当前操作及原始调用身份。</param>
    /// <param name="operation">不含资源映射的操作声明。</param>
    /// <returns>限定到当前操作的授权请求，无有效声明或必须绑定资源时为空引用。</returns>
    private static List<AuthorizationRequest>? ResolveOperationOnly(CallContext call, PluginCapabilityInfo operation)
    {
        var permissions = operation.Permissions;
        bool currentStatus = operation.Id == MediaStatus && operation.Parameters.Length == 0 && permissions is [MediaStatus];
        if (permissions.Length == 0 || !currentStatus && RequiredPermission(call.CapabilityId) != null)
            return null;

        var requests = new List<AuthorizationRequest>(permissions.Length);
        foreach (var permission in permissions)
        {
            if (string.IsNullOrWhiteSpace(permission) || !currentStatus && RequiredPermission(permission) != null)
                return null;
            if (requests.Any(item => item.Permission == permission))
                continue;
            requests.Add(new AuthorizationRequest
            {
                Caller = call.OriginalCaller,
                SessionId = call.SessionId,
                TargetPluginId = call.TargetPluginId,
                CapabilityId = call.CapabilityId,
                Permission = permission,
                ResourceType = "Operation",
                Resource = call.CapabilityId,
                Risk = RiskOf(permission)
            });
        }
        return requests;
    }

    #endregion

    #region 权限与资源

    /// <summary>
    /// 按桌面权限标识判断风险，受限操作逐次确认。
    /// </summary>
    /// <param name="permission">由宿主登记的权限标识。</param>
    /// <returns>执行端风险等级。</returns>
    internal static OperationRisk RiskOf(string permission) => permission switch
    {
        ProgramExecute or FileTransfer or FileDelete or HistoryClear => OperationRisk.High,
        MediaStatus or "torrents.status" or "torrents.list" => OperationRisk.Low,
        _ => OperationRisk.Medium
    };

    /// <summary>
    /// 将高风险操作的确认内容与可持久化的资源范围分离。
    /// </summary>
    /// <param name="permission">本次权限。</param>
    /// <param name="details">真实参数或接收方。</param>
    /// <returns>仅供本次确认的说明。</returns>
    private static string? FormatDetails(string permission, string? details) => permission switch
    {
        ProgramExecute => "启动参数：" + details,
        FileTransfer => "接收方：" + details,
        _ => null
    };

    /// <summary>
    /// 确定已知操作必须声明的资源权限。
    /// </summary>
    /// <param name="id">操作标识或权限标识。</param>
    /// <returns>不能省略的权限，未指定固定资源要求时为空引用。</returns>
    internal static string? RequiredPermission(string id) => id switch
    {
        HistoryCapabilities.BrowseQuery or HistoryCapabilities.WatchQuery or HistoryCapabilities.DownloadQuery
            => PluginPermissions.HistoryQuery,
        _ => RequiredResource(id) != null ? id : null
    };

    /// <summary>
    /// 核对历史查询操作与实际类别，禁止用其他类别的许可查询记录。
    /// </summary>
    /// <param name="capabilityId">本次历史查询能力。</param>
    /// <param name="value">从业务实参提取的历史类别。</param>
    /// <returns>仅在操作与类别一致时允许继续校验。</returns>
    private static bool MatchesHistoryCategory(string capabilityId, object? value) => capabilityId switch
    {
        HistoryCapabilities.BrowseQuery => value is HistoryCategory.Browse,
        HistoryCapabilities.WatchQuery => value is HistoryCategory.Watch,
        HistoryCapabilities.DownloadQuery => value is HistoryCategory.Download,
        _ => false
    };

    /// <summary>
    /// 限制每项已知权限可接受的目标类型。
    /// </summary>
    /// <param name="permission">契约权限标识。</param>
    /// <param name="type">实际资源类型。</param>
    /// <returns>权限与资源类型是否匹配。</returns>
    internal static bool Matches(string permission, string type) =>
        RequiredResource(permission) is { } resource &&
        (type == resource || permission == FileRead && type == nameof(ResourceType.Directory) ||
            permission == DownloadCreate && type == nameof(ResourceType.Task));

    /// <summary>
    /// 给出已知权限要求的资源类型，读取文件时还允许授予所属目录范围。
    /// </summary>
    /// <param name="permission">契约权限标识。</param>
    /// <returns>权限要求的资源类型，未知映射为空引用。</returns>
    private static string? RequiredResource(string permission) => permission switch
    {
        MediaStatus or MediaPlay or MediaPause or "media.show" or "media.seek" or "media.close" => nameof(ResourceType.Session),
        "torrents.pause" or "torrents.resume" or "torrents.cancel" or "torrents.remove" or
            "torrents.priority" or "torrents.seed.start" or "torrents.seed.stop" or "torrents.status" => nameof(ResourceType.Task),
        PluginPermissions.HistoryQuery or HistoryPolicyRead or HistoryPolicyWrite or HistoryClear => nameof(ResourceType.History),
        DirectoryList or DownloadCreate => nameof(ResourceType.Directory),
        FileRead or FileDelete or ProgramExecute or FileTransfer => nameof(ResourceType.File),
        _ => null
    };

    /// <summary>
    /// 从任务或业务会话标识中取得原提供者和资源标识。
    /// </summary>
    /// <param name="type">声明的资源类型。</param>
    /// <param name="value">本次调用的实际资源。</param>
    /// <returns>有效的归属与标识，无法确定时归属为空。</returns>
    internal static (string? Owner, Guid Id) ReadIdentity(ResourceType type, object? value) => (type, value) switch
    {
        (ResourceType.Task, PluginTaskId task) when task.TaskId != Guid.Empty && !string.IsNullOrWhiteSpace(task.PluginId)
            => (task.PluginId, task.TaskId),
        (ResourceType.Session, PluginSessionId session) when session.SessionId != Guid.Empty && !string.IsNullOrWhiteSpace(session.PluginId)
            => (session.PluginId, session.SessionId),
        _ => default
    };

    /// <summary>
    /// 核对资源归属并读取强类型标识及文件系统目标。
    /// </summary>
    /// <param name="type">声明的资源类型。</param>
    /// <param name="value">实际资源值。</param>
    /// <param name="provider">选定的提供者或事件发布者。</param>
    /// <returns>可比较的目标，无效时返回空引用。</returns>
    internal static string? ReadResource(ResourceType type, object? value, string provider)
    {
        if (type is ResourceType.Session or ResourceType.Task)
        {
            var (owner, id) = ReadIdentity(type, value);
            return owner == provider ? id.ToString("D") : null;
        }
        if (type == ResourceType.History)
            return value is HistoryCategory category ? Enum.GetName(category) : null;
        if (value is not string text || string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
            return null;
        if (type == ResourceType.Plugin)
            return PluginInfo.IsValidId(text) ? text : null;
        if (type is not (ResourceType.File or ResourceType.Directory))
            return null;

        // 仅接受本地盘符绝对路径。逐级拒绝符号链接、联接点和设备路径。
        if (text.Length < 3 || !char.IsAsciiLetter(text[0]) || text[1] != ':' ||
            !Path.IsPathFullyQualified(text) || text.AsSpan(2).Contains(':'))
            return null;
        try
        {
            string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(text));
            for (string? part = path; part != null; part = Path.GetDirectoryName(part))
            {
                if (part.EndsWith('.') || part.EndsWith(' '))
                    return null;
                var attributes = File.GetAttributes(part);
                if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                    (part == path && attributes.HasFlag(FileAttributes.Directory) != (type == ResourceType.Directory)))
                    return null;
            }
            return path;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    #endregion

    /// <summary>
    /// 判断当前授权是否精确匹配或覆盖同一目录树内的请求。
    /// </summary>
    /// <param name="grant">用户确认的会话许可。</param>
    /// <param name="request">实际请求。</param>
    /// <returns>授权是否覆盖该请求。</returns>
    internal static bool Covers(AuthorizationRequest grant, AuthorizationRequest request)
    {
        if (grant.Caller != request.Caller ||
            grant.Duration != AuthorizationDuration.Persistent &&
                (grant.Duration != AuthorizationDuration.Session || grant.SessionId != request.SessionId) ||
            grant.TargetPluginId != request.TargetPluginId ||
            grant.CapabilityId != request.CapabilityId || grant.Permission != request.Permission)
            return false;
        if (grant.ResourceType == request.ResourceType && grant.Resource == request.Resource)
            return true;
        return CoversDirectory(grant, request.ResourceType, request.Resource);
    }

    /// <summary>
    /// 判断已授权目录是否包含指定文件或子目录。
    /// </summary>
    /// <param name="grant">已核对调用身份的授权。</param>
    /// <param name="type">目标资源类型。</param>
    /// <param name="resource">已规范化的目标路径。</param>
    /// <returns>目标位于授权目录中时返回真。</returns>
    internal static bool CoversDirectory(AuthorizationRequest grant, string type, string resource)
    {
        if (grant.ResourceType != nameof(ResourceType.Directory) ||
            type is not (nameof(ResourceType.Directory) or nameof(ResourceType.File)) ||
            !resource.StartsWith(grant.Resource, StringComparison.Ordinal))
            return false;
        return Path.EndsInDirectorySeparator(grant.Resource) ||
            resource.Length > grant.Resource.Length && resource[grant.Resource.Length] == Path.DirectorySeparatorChar;
    }
}
