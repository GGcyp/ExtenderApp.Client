using System.Runtime.ExceptionServices;

namespace ExtenderApp.Contracts
{
    /// <summary>
    /// 表示一个操作的结果，不包含返回值。
    /// </summary>
    public readonly struct Result : IEquatable<Result>
    {
        /// <summary>
        /// 保存失败时的错误码，零初始化的结构体按内部错误处理。
        /// </summary>
        private readonly string? _errorCode;

        public const string DefaultSuccessMessage = "OK";
        public const string DefaultFailureMessage = "Failure";
        public const string DefaultMessage = "No message provided";

        /// <summary>
        /// 获取与结果相关的可选消息。
        /// </summary>
        public string? Message { get; }

        /// <summary>
        /// 获取稳定的失败错误码，成功时为空。
        /// </summary>
        public string? ErrorCode => IsSuccess ? null : _errorCode ?? ErrorCodes.InternalError;

        /// <summary>
        /// 获取与失败结果相关的异常（如有）。
        /// </summary>
        public Exception? ResultException { get; }

        /// <summary>
        /// 获取一个值，该值指示操作是否成功。
        /// </summary>
        public bool IsSuccess { get; }

        /// <summary>
        /// 获取一个值，该值指示结果是否包含异常。 只有当结果表示失败且包含异常时才为 true。
        /// </summary>
        public bool HasException => ResultException != null;

        /// <summary>
        /// 初始化 <see cref="Result"/> 结构的新实例。
        /// </summary>
        /// <param name="isSuccess">操作是否成功。</param>
        /// <param name="message">与结果相关的可选消息。</param>
        /// <param name="exception">与结果相关的异常。</param>
        /// <param name="errorCode">调用方指定的错误码，成功时忽略。</param>
        public Result(bool isSuccess, string? message = null, Exception? exception = null, string? errorCode = null)
        {
            IsSuccess = isSuccess;
            Message = message;
            ResultException = exception;
            _errorCode = isSuccess ? null : ResolveErrorCode(errorCode, exception);
        }

        /// <summary>
        /// 优先保留明确的错误码，未指定时区分超时与其他失败。
        /// </summary>
        /// <param name="errorCode">业务或公共服务提供的错误码。</param>
        /// <param name="exception">关联的内部诊断异常。</param>
        /// <returns>失败结果的稳定错误码。</returns>
        internal static string ResolveErrorCode(string? errorCode, Exception? exception) =>
            !string.IsNullOrWhiteSpace(errorCode) ? errorCode :
            exception is TimeoutException ? ErrorCodes.Timeout : ErrorCodes.InternalError;

        /// <summary>
        /// 返回当前结果的字符串表示形式。
        /// </summary>
        /// <returns>描述结果状态和消息的字符串。</returns>
        public override string ToString()
        {
            return string.Format("{0}，返回信息{1}", IsSuccess ? DefaultSuccessMessage : DefaultFailureMessage, Message ?? (IsSuccess ? DefaultSuccessMessage : DefaultMessage));
        }

        /// <summary>
        /// 比较两个结果的状态、错误码、消息和诊断异常。
        /// </summary>
        /// <param name="other">待比较的结果。</param>
        /// <returns>所有结果字段均相等时返回真。</returns>
        public bool Equals(Result other)
        {
            return IsSuccess == other.IsSuccess &&
                   ErrorCode == other.ErrorCode &&
                   Message == other.Message &&
                   ResultException == other.ResultException;
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return obj is Result other && Equals(other);
        }

        /// <summary>
        /// 根据结果的相等性字段计算哈希值。
        /// </summary>
        /// <returns>当前结果的哈希值。</returns>
        public override int GetHashCode()
        {
            return HashCode.Combine(IsSuccess, ErrorCode, Message, ResultException);
        }

        /// <summary>
        /// 如果操作失败且包含异常，则重新抛出该异常。 注意：此方法会重置堆栈跟踪，使其始于当前调用点。
        /// </summary>
        public void ThrowExceptionIfError()
        {
            if (!IsSuccess && ResultException != null)
            {
                throw ResultException;
            }
        }

        /// <summary>
        /// 如果操作失败且包含异常，则重新抛出该异常，并保留原始的堆栈跟踪信息。
        /// </summary>
        public void ThrowExceptionWithOriginalStackTraceIfError()
        {
            if (!IsSuccess && ResultException != null)
            {
                ExceptionDispatchInfo.Capture(ResultException).Throw();
            }
        }

        public static bool operator ==(Result left, Result right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(Result left, Result right)
        {
            return !(left == right);
        }

        #region 结果创建与组合

        /// <summary>
        /// 创建一个表示成功的 <see cref="Result"/>。
        /// </summary>
        public static Result Success(string? message = DefaultSuccessMessage) => new(true, message);

        /// <summary>
        /// 创建一个表示不成功的 <see cref="Result"/>。
        /// </summary>
        /// <param name="message">向调用方说明失败原因的消息。</param>
        /// <param name="exception">仅供内部诊断的异常。</param>
        /// <param name="errorCode">用于区分失败原因的稳定错误码。</param>
        /// <returns>不含业务数据的失败结果。</returns>
        public static Result Failure(string? message = DefaultFailureMessage, Exception? exception = null, string? errorCode = null)
            => new(false, message, exception, errorCode);

        /// <summary>
        /// 创建一个表示异常的 <see cref="Result"/>。
        /// </summary>
        /// <param name="exception">捕获到的异常。</param>
        public static Result FromException(Exception exception) => new(false, exception.Message, exception);

        /// <summary>
        /// 创建一个表示异常的 <see cref="Result"/>。
        /// </summary>
        /// <param name="exception">捕获到的异常。</param>
        /// <param name="message">与异常相关的自定义消息。</param>
        public static Result FromException(Exception exception, string message) => new(false, message, exception);

        /// <summary>
        /// 创建一个表示成功的 <see cref="Result{T}"/>。
        /// </summary>
        public static Result<T> Success<T>(T data, string? message = DefaultSuccessMessage) => new(true, data, message);

        /// <summary>
        /// 创建一个表示不成功的 <see cref="Result{T}"/>。
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="data">操作返回的数据。</param>
        /// <param name="message"></param>
        /// <returns></returns>
        public static Result<T> Failure<T>(T data, string? message = DefaultFailureMessage) => new(false, data, message);

        /// <summary>
        /// 创建一个表示不成功的 <see cref="Result{T}"/>。
        /// </summary>
        /// <typeparam name="T">操作返回的数据类型。</typeparam>
        /// <param name="message">向调用方说明失败原因的消息。</param>
        /// <param name="exception">仅供内部诊断的异常。</param>
        /// <param name="errorCode">用于区分失败原因的稳定错误码。</param>
        /// <returns>数据为默认值的失败结果。</returns>
        public static Result<T> Failure<T>(string? message = DefaultFailureMessage, Exception? exception = null, string? errorCode = null)
            => new(false, default, message, exception, errorCode);

        /// <summary>
        /// 创建一个表示异常的 <see cref="Result{T}"/>。
        /// </summary>
        public static Result<T> FromException<T>(Exception exception) => new(false, default, exception.Message, exception);

        /// <summary>
        /// 创建一个表示异常的 <see cref="Result{T}"/>。
        /// </summary>
        public static Result<T> FromException<T>(Exception exception, string message) => new(false, default, message, exception);

        /// <summary>
        /// 创建一个表示异常的 <see cref="Result{TValue}"/>，其中异常类型由类型参数 <typeparamref name="TException"/> 指定，并使用默认构造函数实例化该异常。
        /// </summary>
        /// <typeparam name="TValue"></typeparam>
        /// <typeparam name="TException"></typeparam>
        /// <returns></returns>
        /// <exception cref="TException"></exception>
        public static Result FromException<TValue, TException>() where TException : Exception, new()
        {
            try
            {
                throw new TException();
            }
            catch (Exception)
            {
                return FromException<TValue>(new TException());
            }
        }

        /// <summary>
        /// 合并两个操作结果，均失败时合并消息并保留首个失败的错误码和诊断异常。
        /// </summary>
        /// <param name="result1">第一个结果。</param>
        /// <param name="result2">第二个结果。</param>
        /// <returns>逻辑与组合的结果。</returns>
        public static Result And(Result result1, Result result2)
        {
            if (result1.IsSuccess && result2.IsSuccess)
            {
                return Success();
            }
            else if (!result1.IsSuccess && !result2.IsSuccess)
            {
                return Failure($"{result1.Message}；{result2.Message}", result1.ResultException, result1.ErrorCode);
            }
            return result1.IsSuccess ? result2 : result1;
        }

        #endregion

        /// <summary>
        /// 定义从 <see cref="Result"/> 到其成功状态 <see cref="bool"/> 的隐式转换。
        /// </summary>
        public static implicit operator bool(Result result)
            => result.IsSuccess;

        /// <summary>
        /// 定义从 <see cref="Result"/> 到其消息字符串的隐式转换。
        /// </summary>
        public static implicit operator string?(Result result)
            => result.Message;

        public static implicit operator Exception?(Result result)
            => result.ResultException;

        public static implicit operator ValueTask<Result>(Result result)
            => ValueTask.FromResult(result);
    }

    /// <summary>
    /// 表示一个操作的结果，包含一个类型为 <typeparamref name="T"/> 的返回值。
    /// </summary>
    /// <typeparam name="T">返回值的类型。</typeparam>
    public readonly struct Result<T> : IEquatable<Result<T>>
    {
        /// <summary>
        /// 保存失败时的错误码，零初始化的结构体按内部错误处理。
        /// </summary>
        private readonly string? _errorCode;

        /// <summary>
        /// 获取稳定的失败错误码，成功时为空。
        /// </summary>
        public string? ErrorCode => IsSuccess ? null : _errorCode ?? ErrorCodes.InternalError;

        /// <summary>
        /// 获取一个值，该值指示操作是否成功。
        /// </summary>
        public bool IsSuccess { get; }

        /// <summary>
        /// 获取一个值，该值指示结果是否包含异常。 只有当结果表示失败且包含异常时才为 true。
        /// </summary>
        public bool HasException => ResultException != null;

        /// <summary>
        /// 获取与结果相关的可选消息。
        /// </summary>
        public string? Message { get; }

        /// <summary>
        /// 获取与失败结果相关的异常（如有）。
        /// </summary>
        public Exception? ResultException { get; }

        /// <summary>
        /// 获取操作返回的数据。
        /// </summary>
        public T? Value { get; }

        public Result(bool isSuccess) : this(isSuccess, default, null, null)
        {
        }

        /// <summary>
        /// 初始化 <see cref="Result{T}"/> 结构的新实例。
        /// </summary>
        /// <param name="isSuccess">操作是否成功。</param>
        /// <param name="data">操作返回的数据。</param>
        /// <param name="message">与结果相关的可选消息。</param>
        /// <param name="exception">与结果相关的异常。</param>
        /// <param name="errorCode">调用方指定的错误码，成功时忽略。</param>
        public Result(bool isSuccess, T? data, string? message = null, Exception? exception = null, string? errorCode = null)
        {
            IsSuccess = isSuccess;
            Value = data;
            Message = message;
            ResultException = exception;
            _errorCode = isSuccess ? null : Result.ResolveErrorCode(errorCode, exception);
        }

        /// <summary>
        /// 如果操作失败且包含异常，则重新抛出该异常。 注意：此方法会重置堆栈跟踪，使其始于当前调用点。
        /// </summary>
        public void ThrowExceptionIfError()
        {
            if (!IsSuccess && ResultException != null)
            {
                throw ResultException;
            }
        }

        /// <summary>
        /// 如果操作失败且包含异常，则重新抛出该异常，并保留原始的堆栈跟踪信息。
        /// </summary>
        public void ThrowExceptionWithOriginalStackTraceIfError()
        {
            if (!IsSuccess && ResultException != null)
            {
                ExceptionDispatchInfo.Capture(ResultException).Throw();
            }
        }

        /// <summary>
        /// 比较两个结果的状态、错误码、数据、消息和诊断异常。
        /// </summary>
        /// <param name="other">待比较的结果。</param>
        /// <returns>所有结果字段均相等时返回真。</returns>
        public bool Equals(Result<T> other)
        {
            return IsSuccess == other.IsSuccess &&
                   ErrorCode == other.ErrorCode &&
                   EqualityComparer<T?>.Default.Equals(Value, other.Value) &&
                   Message == other.Message &&
                   EqualityComparer<Exception?>.Default.Equals(ResultException, other.ResultException);
        }

        /// <inheritdoc/>
        public override bool Equals(object? obj)
        {
            return obj is Result<T> other && Equals(other);
        }

        /// <summary>
        /// 根据结果的相等性字段计算哈希值。
        /// </summary>
        /// <returns>当前结果的哈希值。</returns>
        public override int GetHashCode()
        {
            return HashCode.Combine(IsSuccess, ErrorCode, Value, Message, ResultException);
        }

        /// <summary>
        /// 返回当前结果的字符串表示形式。
        /// </summary>
        /// <returns>描述结果状态、消息和数据的字符串。</returns>
        public override string ToString()
        {
            return string.Format("{0}，返回信息{1}，数据：{2}", IsSuccess ? Result.DefaultSuccessMessage : Result.DefaultFailureMessage, Message ?? (IsSuccess ? Result.DefaultSuccessMessage : Result.DefaultMessage), Value?.ToString() ?? "null");
        }

        public static bool operator ==(Result<T> left, Result<T> right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(Result<T> left, Result<T> right)
        {
            return !(left == right);
        }

        /// <summary>
        /// 定义从 <see cref="Result{T}"/> 到其成功状态 <see cref="bool"/> 的隐式转换。
        /// </summary>
        public static implicit operator bool(Result<T> result)
            => result.IsSuccess;

        /// <summary>
        /// 定义从 <see cref="Result{T}"/> 到其消息字符串的隐式转换。
        /// </summary>
        public static implicit operator string?(Result<T> result)
            => result.Message;

        /// <summary>
        /// 移除业务数据，保留结果状态、错误码、消息和诊断异常。
        /// </summary>
        /// <param name="result">待转换的泛型结果。</param>
        /// <returns>保留错误信息的非泛型结果。</returns>
        public static implicit operator Result(Result<T> result)
            => new Result(result.IsSuccess, result.Message, result.ResultException, result.ErrorCode);

        /// <summary>
        /// 定义从 <see cref="Result{T}"/> 到其数据类型 <typeparamref name="T"/> 的隐式转换。
        /// </summary>
        public static implicit operator T?(Result<T> result)
            => result.Value;

        public static explicit operator Result<T>(T data)
            => Result.Success(data);

        public static implicit operator ValueTask<Result<T>>(Result<T> result)
            => ValueTask.FromResult(result);

        public static implicit operator Exception?(Result<T> result)
            => result.ResultException;
    }
}
