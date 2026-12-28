using ExtenderApp.Plugin.Contracts;
using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.Services;

/// <summary>
/// 宿主长期授权记录，仅保存用户明确确认的选择。
/// </summary>
[BinaryObject(Version = 1)]
internal sealed class PermissionStoreData : IDataRoot
{
    /// <summary>
    /// 宿主资料用途，不参与帧编码。
    /// </summary>
    public static string Purpose => "permissions";

    /// <summary>
    /// 首次创建时为空，读取已有资料时不可缺失。
    /// </summary>
    [BinaryMember(1, IsRequired = true)]
    public List<PermissionEntryData> Entries { get; set; } = [];

    /// <summary>
    /// 逐条核对长期授权，不允许无效记录进入宿主资料。
    /// </summary>
    /// <returns>所有长期决定均具备有效身份、权限与范围时返回真。</returns>
    public bool IsValidForStorage() => Entries != null && Entries.TrueForAll(AuthorizationService.IsValid);
}

/// <summary>
/// 宿主长期授权记录中的单条记录。
/// </summary>
[BinaryObject]
internal sealed class PermissionEntryData
{
    /// <summary>
    /// 发起本次调用的原始主体类型。
    /// </summary>
    [BinaryMember(1, IsRequired = true)]
    public CallerType CallerType { get; set; }

    /// <summary>
    /// 原始主体标识。
    /// </summary>
    [BinaryMember(2, IsRequired = true)]
    public string CallerId { get; set; } = string.Empty;

    /// <summary>
    /// 目标插件标识。
    /// </summary>
    [BinaryMember(3, IsRequired = true)]
    public string TargetPluginId { get; set; } = string.Empty;

    /// <summary>
    /// 公开操作标识。
    /// </summary>
    [BinaryMember(4, IsRequired = true)]
    public string CapabilityId { get; set; } = string.Empty;

    /// <summary>
    /// 被授予或拒绝的权限。
    /// </summary>
    [BinaryMember(5, IsRequired = true)]
    public string PermissionId { get; set; } = string.Empty;

    /// <summary>
    /// 限定资源的类型，纯操作权限为空。
    /// </summary>
    [BinaryMember(6)]
    public ResourceType? ResourceType { get; set; }

    /// <summary>
    /// 授权的具体资源范围。
    /// </summary>
    [BinaryMember(7)]
    public string? ResourceScope { get; set; }

    /// <summary>
    /// 用户的长期决定。
    /// </summary>
    [BinaryMember(8, IsRequired = true)]
    public PersistentPermissionDecision Decision { get; set; }
}

/// <summary>
/// 可持久保存的授权结果，不包含单次或会话许可。
/// </summary>
internal enum PersistentPermissionDecision
{
    /// <summary>
    /// 无效决定，不能授予权限。
    /// </summary>
    Invalid = 0,

    /// <summary>
    /// 用户长期允许。
    /// </summary>
    AllowAlways = 1,

    /// <summary>
    /// 用户始终拒绝。
    /// </summary>
    DenyAlways = 2
}
