using System.Text.Json.Serialization;

namespace ExtenderApp.Contracts;

/// <summary>
/// 首次启动和已有实例交接共用的请求，保留发起进程的参数边界及路径基准。
/// </summary>
/// <param name="Arguments">不包含可执行文件名的原始启动参数。</param>
/// <param name="WorkingDirectory">发起进程的工作目录绝对路径。</param>
/// <param name="ProtocolVersion">启动参数交接协议版本。</param>
public sealed record StartupRequest(
    [property: JsonRequired] string[] Arguments,
    [property: JsonRequired] string WorkingDirectory,
    [property: JsonRequired] int ProtocolVersion = StartupRequest.CurrentProtocolVersion)
{
    /// <summary>
    /// 当前支持的启动参数交接协议版本。
    /// </summary>
    public const int CurrentProtocolVersion = 1;
}
