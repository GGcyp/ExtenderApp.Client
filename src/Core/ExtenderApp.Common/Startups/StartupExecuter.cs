using ExtenderApp.Abstract;
using ExtenderApp.Contracts;

namespace ExtenderApp.Common.Startups;

/// <summary>
/// 顺序等待启动项，注入的启动项由根容器统一释放。
/// </summary>
internal class StartupExecuter : DisposableObject, IStartupExecuter
{
    /// <summary>
    /// 按注册顺序解析的启动项。
    /// </summary>
    private readonly IEnumerable<IStartupExecute> _startupExecutes;

    /// <summary>
    /// 接收容器管理的启动项。
    /// </summary>
    /// <param name="startupExecutes">启动项集合。</param>
    public StartupExecuter(IEnumerable<IStartupExecute> startupExecutes)
    {
        _startupExecutes = startupExecutes;
    }

    /// <summary>
    /// 逐项等待启动完成并向宿主传递失败。
    /// </summary>
    /// <returns>所有启动项完成的任务。</returns>
    public async ValueTask ExecuteAsync()
    {
        foreach (var startupExecute in _startupExecutes)
            await startupExecute.ExecuteAsync();
    }
}
