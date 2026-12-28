using System.Text.Json.Serialization;

namespace ExtenderApp.Contracts;

/// <summary>
/// 区分宿主是否受理启动请求及实际处理是否成功。
/// </summary>
/// <param name="Accepted">宿主是否已接收并承担处理责任。</param>
/// <param name="Succeeded">窗口激活或目标打开操作是否成功。</param>
/// <param name="Message">交接或处理结果的用户提示。</param>
public sealed record StartupRequestResult(
    [property: JsonRequired] bool Accepted,
    [property: JsonRequired] bool Succeeded,
    [property: JsonRequired] string Message);
