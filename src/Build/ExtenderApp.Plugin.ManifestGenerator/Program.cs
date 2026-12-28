using System.Reflection;
using System.Text.Json.Nodes;
using ExtenderApp.Plugin.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;
using ExtenderApp.Contracts;

namespace ExtenderApp.Plugin.ManifestGenerator;

/// <summary>
/// 将手写基础配置和公开契约元数据合并为插件发行清单。
/// </summary>
internal static class Program
{
    #region 清单生成

    /// <summary>
    /// 校验源清单版本与基础配置，生成通过能力校验的插件发行清单。
    /// </summary>
    /// <param name="args">依次为源清单、插件程序集、输出清单和引用程序集路径列表。</param>
    /// <returns>生成成功返回零，生成失败返回非零值。</returns>
    private static int Main(string[] args)
    {
        if (args.Length != 4)
        {
            Console.Error.WriteLine("请指定源清单、插件程序集、输出清单和引用程序集路径列表。");
            return 1;
        }

        PluginInfo info = default;
        try
        {
            var options = new JsonSerializerOptions
            {
                AllowDuplicateProperties = false,
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
            };
            var source = JsonSerializer.Deserialize<JsonObject>(File.ReadAllBytes(args[0]), options)
                ?? throw new InvalidDataException("清单必须是 JSON 对象。");
            info = source.Deserialize<PluginInfo>(options);
            info.ValidateMetadata(DesktopPluginInfo.ManifestVersion, DesktopPluginInfo.HostContractVersion);
            var desktop = source.Deserialize<DesktopPluginInfo>(options);
            desktop.Validate();
            if (source.ContainsKey(nameof(PluginInfo.Capabilities)))
                throw new InvalidDataException("Capabilities 由构建生成，请从源清单中移除该字段。");
            if (!string.Equals(desktop.Startup, Path.GetFileName(args[1]), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Startup 必须与插件程序集文件名 {Path.GetFileName(args[1])} 一致。");

            info.Capabilities = ReadCapabilities(args[1], args[3]);
            info.ValidateCapabilities();
            source[nameof(PluginInfo.Capabilities)] = JsonSerializer.SerializeToNode(info.Capabilities, options);
            File.WriteAllBytes(args[2], JsonSerializer.SerializeToUtf8Bytes(source, options));
            // 标准输出仅传递已校验的私有依赖目录，供 MSBuild 的复制任务使用。
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(desktop.Pack ?? ProgramDirectory.PACKNAME);
            return 0;
        }
        catch (Exception ex)
        {
            string identity = PluginInfo.IsValidId(info.Id) ? $"（{info.Id}）" : string.Empty;
            Console.Error.WriteLine($"{args[0]}: error: 插件清单生成失败{identity}，{ex.Message}");
            return 1;
        }
    }

    #endregion

    #region 契约元数据

    /// <summary>
    /// 在只读元数据上下文中识别插件入口，仅提取入口明确提供的接口及其继承接口的操作。
    /// </summary>
    /// <param name="assemblyPath">插件入口程序集的完整路径。</param>
    /// <param name="referencesPath">编译引用路径列表，包含目标框架的参考程序集。</param>
    /// <returns>按操作标识排序的能力声明。</returns>
    private static PluginCapabilityInfo[] ReadCapabilities(string assemblyPath, string referencesPath)
    {
        var resolver = new PathAssemblyResolver(File.ReadLines(referencesPath).Append(assemblyPath));
        using var context = new MetadataLoadContext(resolver, "System.Runtime");
        var assembly = context.LoadFromAssemblyPath(assemblyPath);
        var contracts = context.LoadFromAssemblyName("ExtenderApp.Plugin.Contracts");
        var pluginType = context.LoadFromAssemblyName("ExtenderApp.Desktop.Plugin.Contracts").GetType("ExtenderApp.Plugin.Contracts.IPlugin", true)!;
        var providerType = contracts.GetType("ExtenderApp.Plugin.Contracts.PluginProviderAttribute", true)!;
        var contractType = contracts.GetType("ExtenderApp.Plugin.Contracts.PluginContractAttribute", true)!;
        var capabilityType = contracts.GetType("ExtenderApp.Plugin.Contracts.PluginCapabilityAttribute", true)!;
        var resourceAttribute = contracts.GetType("ExtenderApp.Plugin.Contracts.PluginResourceAttribute", true)!;
        var entries = assembly.GetTypes().Where(type => type.IsClass && !type.IsAbstract &&
            !type.ContainsGenericParameters && pluginType.IsAssignableFrom(type)).ToArray();
        if (entries.Length != 1)
            throw new InvalidDataException($"插件需有一个 IPlugin 入口，实际找到 {entries.Length} 个。");
        if (entries[0].GetConstructor(Type.EmptyTypes) == null)
            throw new InvalidDataException($"入口 {entries[0].FullName} 必须提供宿主可调用的公开无参构造函数。");

        var generated = new GeneratedOperations();
        History.Contracts.Generated.PluginBindings.Register(generated);
        Media.Contracts.Generated.PluginBindings.Register(generated);
        Torrents.Contracts.Generated.PluginBindings.Register(generated);
        var capabilities = new List<PluginCapabilityInfo>();
        foreach (var provider in entries[0].CustomAttributes.Where(item => item.AttributeType == providerType))
        {
            if (provider.ConstructorArguments[0].Value is not Type contract ||
                !contract.IsInterface || !contract.IsVisible || contract.ContainsGenericParameters)
                throw new InvalidDataException("PluginProvider 必须指定公开且不含未绑定泛型参数的接口。");

            var declaration = contract.CustomAttributes.SingleOrDefault(item => item.AttributeType == contractType)
                ?? throw new InvalidDataException($"公开接口 {contract.FullName} 必须声明 PluginContract。");
            int start = capabilities.Count;
            foreach (var type in contract.GetInterfaces().Prepend(contract))
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance |
                                                      BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    var operation = method.CustomAttributes.SingleOrDefault(item => item.AttributeType == capabilityType)
                        ?? throw new InvalidDataException($"公开方法 {type.FullName}.{method.Name} 必须声明 PluginCapability。");
                    var metadata = ReadOperation(context, declaration, method, operation, resourceAttribute);
                    capabilities.Add(generated.Resolve(contract, metadata));
                }
            }

            if (capabilities.Count == start)
                throw new InvalidDataException($"公开接口 {contract.FullName} 未声明任何插件操作。");
        }

        return capabilities.OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// 仅访问宿主已引用的业务契约生成结果，构建时不执行插件入口程序集。
    /// </summary>
    private sealed class GeneratedOperations : IPluginBindingRegistry
    {
        /// <summary>
        /// 每个契约声明的实际生成结果，跨工程重复标识由登记时拒绝。
        /// </summary>
        private readonly Dictionary<string, (Type Contract, PluginCapabilityInfo Operation)> _operations = new(StringComparer.Ordinal);

        /// <summary>
        /// 采集生成器给出的声明，不创建运行时代理。
        /// </summary>
        /// <typeparam name="TContract">宿主支持的业务契约。</typeparam>
        /// <param name="create">运行时工厂，发布工具不调用。</param>
        /// <param name="operations">生成的完整方法和参数描述。</param>
        public void Register<TContract>(Func<ICapabilityDispatcher, string?, TContract> create,
            params PluginCapabilityInfo[] operations) where TContract : class
        {
            foreach (var operation in operations)
                if (!_operations.TryAdd(operation.Id, (typeof(TContract), operation)))
                    throw new InvalidDataException($"不同契约声明了重复操作 {operation.Id}。");
        }

        /// <summary>
        /// 核对插件引用的实际契约与生成器登记结果，清单直接使用生成声明。
        /// </summary>
        /// <param name="contract">元数据中的提供者契约。</param>
        /// <param name="metadata">实际发布程序集声明的方法。</param>
        /// <returns>包含完整参数及结果信息的公开操作。</returns>
        internal PluginCapabilityInfo Resolve(Type contract, PluginCapabilityInfo metadata)
        {
            if (!_operations.TryGetValue(metadata.Id, out var item) ||
                item.Contract.AssemblyQualifiedName != contract.AssemblyQualifiedName ||
                item.Operation.ContractVersion != metadata.ContractVersion || !item.Operation.Matches(metadata))
                throw new InvalidDataException($"操作 {metadata.Id} 缺少匹配的宿主生成绑定。");
            return item.Operation;
        }
    }

    /// <summary>
    /// 读取方法签名和特性参数，排除末尾的取消令牌并还原业务结果类型。
    /// </summary>
    /// <param name="context">插件及其依赖的只读元数据上下文。</param>
    /// <param name="contract">提供者公开的契约声明。</param>
    /// <param name="method">声明操作的公开接口方法。</param>
    /// <param name="operation">方法上的能力声明元数据。</param>
    /// <param name="resourceAttribute">元数据上下文中资源声明特性的类型。</param>
    /// <returns>可随插件清单发布的单项能力描述。</returns>
    private static PluginCapabilityInfo ReadOperation(MetadataLoadContext context, CustomAttributeData contract,
        MethodInfo method, CustomAttributeData operation, Type resourceAttribute)
    {
        if (method.IsStatic || method.ContainsGenericParameters || method.IsSpecialName)
            throw new InvalidDataException($"操作 {method.DeclaringType}.{method.Name} 必须是签名确定的实例方法。");

        var args = operation.ConstructorArguments;
        if (args[0].Value is not string id || args[1].Value is not IEnumerable<CustomAttributeTypedArgument> permissions)
            throw new InvalidDataException($"方法 {method.Name} 的操作标识或权限列表为空引用。");

        var mode = PluginExecutionMode.Immediate;
        foreach (var argument in operation.NamedArguments)
        {
            if (argument.MemberName == nameof(PluginCapabilityInfo.ExecutionMode))
                mode = (PluginExecutionMode)Convert.ToInt32(argument.TypedValue.Value);
        }

        var result = ReadResultType(context, method, mode);
        var tokenType = context.CoreAssembly!.GetType(typeof(CancellationToken).FullName!, true)!;

        var parameters = method.GetParameters();
        if (parameters.Length == 0 || parameters[^1].ParameterType != tokenType ||
            parameters[^1].Name != "cancellationToken" || !parameters[^1].IsOptional ||
            parameters[^1].RawDefaultValue != null ||
            parameters[^1].CustomAttributes.Any(item => item.AttributeType == resourceAttribute))
            throw new InvalidDataException($"操作 {id} 必须以 CancellationToken cancellationToken = default 结尾，且令牌不能声明资源。");

        var businessParameters = new PluginParameterInfo[parameters.Length - 1];
        var resources = new List<PluginResourceInfo>();
        for (int i = 0; i < businessParameters.Length; i++)
        {
            var parameter = parameters[i];
            string name = parameter.Name ?? throw new InvalidDataException($"操作 {id} 缺少参数名。");
            if (!IsBusinessType(parameter.ParameterType, tokenType))
                throw new InvalidDataException($"操作 {id} 的业务参数 {name} 不能包含 object、dynamic、取消令牌、引用传参、指针或仅限栈的类型。");

            businessParameters[i] = new PluginParameterInfo { Name = name, Type = PluginCapabilityInfo.GetTypeName(parameter.ParameterType) };
            foreach (var declaration in parameter.CustomAttributes.Where(item => item.AttributeType == resourceAttribute))
                resources.Add(ReadResource(id, name, parameter.ParameterType, declaration));
        }

        return new PluginCapabilityInfo
        {
            ContractId = (string)contract.ConstructorArguments[0].Value!,
            ContractVersion = (string)contract.ConstructorArguments[1].Value!,
            MethodName = method.Name,
            Id = id,
            Parameters = businessParameters,
            ReturnType = PluginCapabilityInfo.GetTypeName(result),
            Permissions = permissions.Select(item => (string)item.Value!).ToArray(),
            Resources = resources.ToArray(),
            ExecutionMode = mode
        };
    }

    /// <summary>
    /// 检查业务参数及其数组元素和泛型实参能否由强类型异步代理传递。
    /// </summary>
    /// <param name="type">待检查的参数类型。</param>
    /// <param name="tokenType">只读元数据上下文中的取消令牌类型。</param>
    /// <returns>类型及其组成部分均符合业务参数约定时返回真。</returns>
    private static bool IsBusinessType(Type type, Type tokenType)
    {
        if (type.IsByRef || type.IsPointer || type.IsFunctionPointer || type == tokenType ||
            type.FullName == "System.Object" ||
            type.CustomAttributes.Any(item => item.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute"))
            return false;
        if (type.IsArray)
            return IsBusinessType(type.GetElementType()!, tokenType);
        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
                if (!IsBusinessType(argument, tokenType))
                    return false;
        }
        return true;
    }

    /// <summary>
    /// 核对资源所属的业务参数或请求属性与资源类型，仅输出取值位置和权限。
    /// </summary>
    /// <param name="id">所属操作标识。</param>
    /// <param name="name">业务参数名称。</param>
    /// <param name="parameterType">业务参数的声明类型。</param>
    /// <param name="declaration">业务参数上的资源声明元数据。</param>
    /// <returns>供核心在实际调用时定位资源的映射。</returns>
    private static PluginResourceInfo ReadResource(string id, string name, Type parameterType, CustomAttributeData declaration)
    {
        var args = declaration.ConstructorArguments;
        if (args[0].Value is not string permission || string.IsNullOrWhiteSpace(permission))
            throw new InvalidDataException($"操作 {id} 的参数 {name} 缺少资源权限。");

        var resourceType = (ResourceType)Convert.ToInt32(args[1].Value);
        string? propertyName = (string?)args[2].Value;
        var valueType = parameterType;
        if (propertyName != null)
        {
            var property = parameterType.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            if (property?.GetMethod?.IsPublic != true || property.GetIndexParameters().Length != 0)
                throw new InvalidDataException($"操作 {id} 的参数 {name} 缺少可公开读取的非索引属性 {propertyName}。");
            valueType = property.PropertyType;
        }

        bool matches = resourceType switch
        {
            ResourceType.File or ResourceType.Directory or ResourceType.Plugin or ResourceType.Node
                or ResourceType.Device or ResourceType.Credential or ResourceType.System => valueType.FullName == "System.String",
            ResourceType.Network => valueType.FullName is "System.String" or "System.UInt16" or "System.Int32",
            ResourceType.Process => valueType.FullName is "System.String" or "System.Int32" or "System.UInt32",
            ResourceType.Task => valueType == declaration.AttributeType.Assembly.GetType("ExtenderApp.Plugin.Contracts.PluginTaskId", true),
            ResourceType.Session => valueType == declaration.AttributeType.Assembly.GetType("ExtenderApp.Plugin.Contracts.PluginSessionId", true),
            ResourceType.History => valueType.IsEnum,
            _ => false
        };
        if (!matches)
            throw new InvalidDataException($"操作 {id} 的参数 {name} 中资源值类型 {valueType} 与 {resourceType} 不匹配。");

        return new PluginResourceInfo
        {
            Permission = permission,
            ResourceType = resourceType,
            ParameterName = name,
            PropertyName = propertyName
        };
    }

    /// <summary>
    /// 校验公开操作的异步返回约定并获取共享结果类型。
    /// </summary>
    /// <param name="context">插件及其依赖的只读元数据上下文。</param>
    /// <param name="method">声明操作的公开接口方法。</param>
    /// <param name="mode">操作声明的执行方式。</param>
    /// <returns>去除异步包装的结果类型。</returns>
    private static Type ReadResultType(MetadataLoadContext context, MethodInfo method, PluginExecutionMode mode)
    {
        var type = method.ReturnType;
        if (type.IsGenericType && type.GetGenericTypeDefinition() ==
            context.CoreAssembly!.GetType(typeof(ValueTask<>).FullName!, true))
        {
            var result = type.GetGenericArguments()[0];
            var contracts = context.LoadFromAssemblyName(typeof(Result).Assembly.GetName().Name!);
            bool hasValue = result.IsGenericType &&
                result.GetGenericTypeDefinition() == contracts.GetType(typeof(Result<>).FullName!, true);
            if (mode == PluginExecutionMode.BackgroundTask)
            {
                var taskId = context.LoadFromAssemblyName("ExtenderApp.Plugin.Contracts")
                    .GetType("ExtenderApp.Plugin.Contracts.PluginTaskId", true)!;
                if (hasValue && result.GetGenericArguments()[0] == taskId)
                    return result;
            }
            else if (hasValue || result == contracts.GetType(typeof(Result).FullName!, true))
                return result;
        }

        if (mode == PluginExecutionMode.BackgroundTask)
            throw new InvalidDataException($"后台操作 {method.DeclaringType}.{method.Name} 必须返回 ValueTask<Result<PluginTaskId>>。");
        throw new InvalidDataException($"操作 {method.DeclaringType}.{method.Name} 必须返回 ValueTask<Result> 或 ValueTask<Result<T>>。");
    }

    #endregion
}
