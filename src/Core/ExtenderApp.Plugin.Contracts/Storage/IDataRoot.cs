namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 标记一份可独立保存的当前版本业务资料，同一所有者的每种用途只对应一个根类型。
/// </summary>
public interface IDataRoot
{
    /// <summary>
    /// 稳定的资料用途，不含目录或扩展名，不作为业务字段序列化。
    /// </summary>
    static abstract string Purpose { get; }

    /// <summary>
    /// 在完整解码或迁移后检查业务内容，不修改对象或运行状态。
    /// </summary>
    /// <returns>资料满足当前根类型的业务约束时返回真。</returns>
    bool IsValidForStorage();
}
