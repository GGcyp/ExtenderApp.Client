using ExtenderApp.Serialization.Contracts;

namespace ExtenderApp.History.Contracts;

/// <summary>
/// 描述单个插件对一类历史的保存策略，关闭记录不改变已有历史的期限。
/// </summary>
[BinaryObject]
public sealed record HistoryRetentionPolicy
{
    /// <summary>
    /// 获取是否允许新增和更新历史。
    /// </summary>
    [BinaryMember(1, IsRequired = true)]
    public bool Enabled { get; init; }

    /// <summary>
    /// 获取保留天数，空值表示长期保存。
    /// </summary>
    [BinaryMember(2)]
    public int? RetentionDays
    {
        get;
        init => field = value is <= 0
            ? throw new ArgumentOutOfRangeException(nameof(value), "保留天数必须为正整数。") : value;
    }

    /// <summary>
    /// 为序列化器创建尚未填充字段的实例。
    /// </summary>
    public HistoryRetentionPolicy()
    {
    }

    /// <summary>
    /// 创建插件持有的历史策略。
    /// </summary>
    /// <param name="enabled">是否开启记录。</param>
    /// <param name="retentionDays">正整数天数，长期保存时为空。</param>
    public HistoryRetentionPolicy(bool enabled, int? retentionDays)
    {
        Enabled = enabled;
        RetentionDays = retentionDays;
    }

    /// <summary>
    /// 为首次配置的插件创建对应类别的默认策略。
    /// </summary>
    /// <param name="category">插件负责的历史类别。</param>
    /// <returns>默认开启记录的保存策略。</returns>
    public static HistoryRetentionPolicy CreateDefault(HistoryCategory category) => category switch
    {
        HistoryCategory.Browse => new(true, 30),
        HistoryCategory.Watch => new(true, 90),
        HistoryCategory.Download => new(true, null),
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    /// <summary>
    /// 在活动发生时判定是否可以记录，禁止将未获准的活动留待退出无痕后补写。
    /// </summary>
    /// <param name="privacy">宿主当前的只读隐私上下文。</param>
    /// <returns>已开启记录且当前不处于无痕模式时返回真。</returns>
    public bool CanRecord(IPrivacyContext privacy) => Enabled && !privacy.IsPrivateMode;

    /// <summary>
    /// 按实际经过的完整天数判断历史是否已到期，不受当前记录开关影响。
    /// </summary>
    /// <param name="activityTime">实际活动时间。</param>
    /// <param name="now">本次加载、查询或清理使用的统一时间。</param>
    /// <returns>达到保留期限时返回真，长期记录始终返回假。</returns>
    public bool IsExpired(DateTimeOffset activityTime, DateTimeOffset now) =>
        RetentionDays is int days && (now - activityTime).Days >= days;
}
