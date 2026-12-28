using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.History.Contracts;

/// <summary>
/// 向插件提供宿主本次运行期间的只读隐私状态。
/// </summary>
public interface IPrivacyContext
{
    /// <summary>
    /// 获取是否暂停新增和更新历史，不影响既有记录查询及必要的任务状态。
    /// </summary>
    bool IsPrivateMode { get; }
}
