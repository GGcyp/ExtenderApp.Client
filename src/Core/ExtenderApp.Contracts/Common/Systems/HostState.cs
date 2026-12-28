namespace ExtenderApp.Contracts;

/// <summary>
/// 宿主从启动到停止的运行状态。
/// </summary>
public enum HostState
{
    Starting,
    Ready,
    ConfirmingExit,
    Stopping,
    StopFailed,
    Stopped
}
