using System.Diagnostics;
using System.Globalization;
using ExtenderApp.Abstract;
using ExtenderApp.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Formatting;

namespace ExtenderApp.Logging
{
    /// <summary>
    /// 将宿主日志输出到当前用户的本地资料目录。
    /// </summary>
    public class LoggingStartup : IStartup, ITextFormatter
    {
        /// <summary>
        /// 注册日志服务，按天或每二十兆字节滚动，保留最近十四份日志。
        /// </summary>
        /// <param name="services">宿主服务集合。</param>
        public void AddService(IServiceCollection services)
        {
            UserDataDirectory.CheckDirectory(UserDataDirectory.RootPath, create: true);
            UserDataDirectory.CheckDirectory(UserDataDirectory.LogsPath, create: true);
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Debug()
                .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
                .Enrich.FromLogContext()
                .WriteTo.File(
                    this,
                    path: Path.Combine(UserDataDirectory.LogsPath, "app-.log"),
                    rollingInterval: RollingInterval.Day,
                    fileSizeLimitBytes: 20 * 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    retainedFileCountLimit: 14
                )
#if DEBUG
                .WriteTo.Debug(this)
#endif
                .CreateLogger();

            services.AddLogging(builder =>
            {
                builder.ClearProviders();
                builder.AddSerilog(Log.Logger, dispose: true);
            });
        }

        #region 诊断脱敏

        /// <summary>
        /// 文件和调试输出共用同一组可公开字段。日志模板、正文、异常文本和任意上下文都不参与渲染。
        /// </summary>
        /// <param name="logEvent">当前结构化日志。</param>
        /// <param name="output">当前日志目标。</param>
        void ITextFormatter.Format(LogEvent logEvent, TextWriter output)
        {
            var component = Scalar(logEvent, "SourceContext") as string;
            bool dispatch = component == typeof(IPluginService).FullName;
            var trace = dispatch ? Scalar(logEvent, "TraceId") switch
            {
                ActivityTraceId remote => remote.ToHexString(),
                string { Length: 32 } text when text.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0 => text,
                _ => logEvent.TraceId?.ToHexString()
            } : logEvent.TraceId?.ToHexString();
            output.Write(logEvent.Timestamp.ToString("O", CultureInfo.InvariantCulture));
            output.Write($" level={logEvent.Level} trace={trace}");
            if (component == null || !component.StartsWith("ExtenderApp.", StringComparison.Ordinal) ||
                !IsIdentifier(component))
            {
                output.WriteLine(" component=External");
                return;
            }

            output.Write($" component={component}");
            if (dispatch)
            {
                if (Scalar(logEvent, "Operation") is string operation && IsIdentifier(operation))
                    output.Write($" operation={operation}");
                if (Scalar(logEvent, "PluginId") is string plugin && IsIdentifier(plugin))
                    output.Write($" plugin={plugin}");
                if (Scalar(logEvent, "OriginalType") is ExtenderApp.Plugin.Contracts.CallerType original)
                    output.Write($" original={original}");
                if (Scalar(logEvent, "DirectType") is ExtenderApp.Plugin.Contracts.CallerType direct)
                    output.Write($" direct={direct}");
                if (Scalar(logEvent, "Outcome") is string outcome && outcome is "denied" or "returned" or "failed" or "timeout")
                    output.Write($" outcome={outcome}");
                if (Scalar(logEvent, "ErrorCode") is string code && code is ErrorCodes.PermissionDenied or ErrorCodes.InternalError or ErrorCodes.Timeout)
                    output.Write($" error={code}");
            }
            if (Scalar(logEvent, "ElapsedMs") is double elapsed && double.IsFinite(elapsed) && elapsed >= 0)
                output.Write(FormattableString.Invariant($" elapsedMs={elapsed:F3}"));
            else if (Scalar(logEvent, "Elapsed") is long startup && startup >= 0)
                output.Write(FormattableString.Invariant($" elapsedMs={startup}"));
            if (logEvent.Exception != null)
            {
                var kind = logEvent.Exception switch
                {
                    IOException => nameof(IOException),
                    InvalidOperationException => nameof(InvalidOperationException),
                    UnauthorizedAccessException => nameof(UnauthorizedAccessException),
                    TimeoutException => nameof(TimeoutException),
                    _ => "Other"
                };
                output.Write($" exception={kind}");
            }
            output.WriteLine();
        }

        /// <summary>
        /// 仅读取指定标量，避免解构或字符串化业务对象。
        /// </summary>
        /// <param name="entry">原始日志事件。</param>
        /// <param name="name">指定诊断字段名。</param>
        /// <returns>标量原值，缺失或非标量时为空。</returns>
        private static object? Scalar(LogEvent entry, string name) =>
            entry.Properties.TryGetValue(name, out var property) && property is ScalarValue scalar ? scalar.Value : null;

        /// <summary>
        /// 限制桌面组件、插件及操作标识，排除路径、查询字符串、长哈希及换行。
        /// </summary>
        /// <param name="value">待写入的标识。</param>
        /// <returns>各段均为短标识时返回真。</returns>
        private static bool IsIdentifier(string value)
        {
            if (value.Length is 0 or > 128)
                return false;
            int length = 0;
            foreach (char item in value)
            {
                if (item == '.')
                {
                    if (length == 0)
                        return false;
                    length = 0;
                }
                else if (++length > 31 || !char.IsAsciiLetterOrDigit(item) && item is not ('_' or '-'))
                    return false;
            }
            return length > 0;
        }

        #endregion
    }
}
