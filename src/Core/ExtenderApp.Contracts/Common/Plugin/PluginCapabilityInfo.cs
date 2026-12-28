namespace ExtenderApp.Contracts;

/// <summary>
/// 描述插件发布清单中的一项公开操作。
/// </summary>
public sealed class PluginCapabilityInfo
{
    /// <summary>
    /// 获取公开接口的稳定契约标识。
    /// </summary>
    public required string ContractId { get; init; }

    /// <summary>
    /// 获取契约的主次版本。
    /// </summary>
    public required string ContractVersion { get; init; }

    /// <summary>
    /// 获取公开接口上的方法名。
    /// </summary>
    public required string MethodName { get; init; }

    /// <summary>
    /// 获取操作的稳定标识。
    /// </summary>
    public required string Id { get; init; }

    /// <summary>
    /// 获取按接口声明顺序排列的参数描述。
    /// </summary>
    public required PluginParameterInfo[] Parameters { get; init; }

    /// <summary>
    /// 获取去除异步包装后的业务结果类型名称。
    /// </summary>
    public required string ReturnType { get; init; }

    /// <summary>
    /// 获取执行操作所需的权限标识。
    /// </summary>
    public required string[] Permissions { get; init; }

    /// <summary>
    /// 获取业务参数声明的全部资源权限映射。
    /// </summary>
    public required PluginResourceInfo[] Resources { get; init; }

    /// <summary>
    /// 获取操作的执行方式。
    /// </summary>
    public required PluginExecutionMode ExecutionMode { get; init; }

    #region 契约匹配

    /// <summary>
    /// 判断清单的结果类型是否满足操作的返回约定。
    /// </summary>
    /// <returns>结果声明有效且后台任务提供返回值时返回真。</returns>
    internal bool HasValidResultType()
    {
        if (ReturnType == typeof(Result).FullName)
            return ExecutionMode == PluginExecutionMode.Immediate;

        string prefix = typeof(Result<>).FullName + "[";
        return ReturnType != null && ReturnType.Length > prefix.Length + 1 &&
            ReturnType.StartsWith(prefix, StringComparison.Ordinal) && ReturnType.EndsWith(']');
    }

    /// <summary>
    /// 判断提供者是否满足调用方的契约版本、方法签名、执行方式与授权声明。
    /// </summary>
    /// <param name="required">调用方生成的操作声明。</param>
    /// <returns>当前操作可承接该调用时返回真。</returns>
    public bool Matches(PluginCapabilityInfo required)
    {
        if (ContractId != required.ContractId || Id != required.Id || MethodName != required.MethodName ||
            ExecutionMode != required.ExecutionMode || ReturnType != required.ReturnType ||
            Parameters.Length != required.Parameters.Length)
            return false;

        if (ContractVersion != required.ContractVersion &&
            (!Version.TryParse(ContractVersion, out var provided) || !Version.TryParse(required.ContractVersion, out var requested) ||
             provided.Build != -1 || requested.Build != -1 || provided.Major != requested.Major || provided.Minor < requested.Minor))
            return false;

        for (int i = 0; i < Parameters.Length; i++)
        {
            if (Parameters[i].Type != required.Parameters[i].Type || Parameters[i].Name != required.Parameters[i].Name)
                return false;
        }

        return Permissions.AsSpan().SequenceEqual(required.Permissions) && Resources.AsSpan().SequenceEqual(required.Resources);
    }

    /// <summary>
    /// 获取清单和生成代理共用的业务类型名称，忽略泛型实参的程序集发行版本。
    /// </summary>
    /// <param name="type">业务参数或去除异步包装后的结果类型。</param>
    /// <returns>包含数组维度和泛型实参的完整类型名称。</returns>
    public static string GetTypeName(Type type)
    {
        if (type.IsPointer || type.IsByRef || type.ContainsGenericParameters || type.FullName == null)
            throw new InvalidDataException($"公开操作包含无法描述的类型 {type}。");
        if (type.IsArray)
            return GetTypeName(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";
        if (!type.IsGenericType)
            return type.FullName;

        return type.GetGenericTypeDefinition().FullName + "[" +
            string.Join(",", type.GetGenericArguments().Select(GetTypeName)) + "]";
    }

    #endregion
}
