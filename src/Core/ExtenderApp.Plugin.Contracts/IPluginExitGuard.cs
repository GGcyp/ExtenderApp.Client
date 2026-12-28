namespace ExtenderApp.Plugin.Contracts;

/// <summary>
/// 插件按需注册的单例退出检查服务，仅报告当前情况，不停止任务或提交修改。
/// </summary>
public interface IPluginExitGuard
{
    /// <summary>
    /// 在用户决定是否退出前收集需要提示的工作和退出影响。
    /// </summary>
    /// <param name="cancellationToken">本次检查或插件运行结束的取消信号。</param>
    /// <returns>需要提示的内容，无风险时返回各项均为空的结果。</returns>
    ValueTask<PluginExitCheckResult> CheckExitAsync(CancellationToken cancellationToken);
}
