using System.Windows;
using ExtenderApp.Contracts;

namespace ExtenderApp;

/// <summary>
/// 在创建根容器前决定进程归属。
/// </summary>
internal static class Starter
{
    /// <summary>
    /// 由入口线程持有实例互斥锁直到宿主清理结束。
    /// </summary>
    /// <param name="args">原始启动参数。</param>
    /// <returns>进程退出码。</returns>
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var request = new StartupRequest(args, Environment.CurrentDirectory);
            using var instance = new SingleInstanceCoordinator();
            if (instance.IsPrimary)
                return new ExtenderApplication_WPF(instance, request).Run();

            var result = instance.ForwardAsync(request).GetAwaiter().GetResult();
            if (!result.Accepted)
                MessageBox.Show(result.Message, "启动交接失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return result.Succeeded ? 0 : 1;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.GetBaseException().Message, "ExtenderApp 启动或运行失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}
