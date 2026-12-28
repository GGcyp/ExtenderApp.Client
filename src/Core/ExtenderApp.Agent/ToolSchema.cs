using System.Text.Json.Nodes;
using ExtenderApp.Plugin.Contracts;

namespace ExtenderApp.Agent;

/// <summary>
/// 从正式业务契约生成的参数描述构建工具输入，不读取或启动插件实现。
/// </summary>
public static class ToolSchema
{
    /// <summary>
    /// 从允许公开的契约登记入口选择唯一操作。
    /// </summary>
    /// <param name="register">业务契约程序集生成的登记方法。</param>
    /// <param name="operationId">本次明确开放的操作。</param>
    /// <returns>正式契约的操作描述。</returns>
    public static PluginCapabilityInfo Find(Action<IPluginBindingRegistry> register, string operationId)
    {
        var selection = new Selection(operationId);
        register(selection);
        return selection.Operation ?? throw new InvalidOperationException("指定工具不在业务契约中。");
    }

    /// <summary>
    /// 保留必填、可空、枚举、字典、数组和递归成员的不同语义。
    /// </summary>
    /// <param name="operation">已通过可见性筛选的生成声明。</param>
    /// <returns>符合 JSON Schema 的输入对象。</returns>
    public static JsonObject Input(PluginCapabilityInfo operation) =>
        ObjectSchema(operation.Parameters, "#", new(StringComparer.Ordinal));

    /// <summary>
    /// 按原顺序生成对象成员及其必填约束。
    /// </summary>
    /// <param name="fields">生成器声明的成员。</param>
    /// <param name="path">当前对象在根结构中的指针。</param>
    /// <param name="parents">当前递归链上的对象类型。</param>
    /// <returns>对象约束。</returns>
    private static JsonObject ObjectSchema(PluginParameterInfo[] fields, string path, Dictionary<string, string> parents)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var field in fields)
        {
            var name = field.Name.Replace("~", "~0").Replace("/", "~1");
            properties.Add(field.Name, Describe(field, $"{path}/properties/{name}", parents));
            if (field.IsRequired)
                required.Add(field.Name);
        }
        return new JsonObject
        {
            ["type"] = "object", ["properties"] = properties, ["required"] = required,
            ["additionalProperties"] = false
        };
    }

    /// <summary>
    /// 将成员描述映射为工具输入，不为未知类型假设字符串转换。
    /// </summary>
    /// <param name="item">参数或嵌套成员。</param>
    /// <param name="path">当前成员的指针。</param>
    /// <param name="parents">祖先类型到本次实际展开路径的映射。</param>
    /// <returns>当前成员的约束。</returns>
    private static JsonObject Describe(PluginParameterInfo item, string path, Dictionary<string, string> parents)
    {
        if (item.IsNullable)
            path += "/anyOf/0";
        var value = new JsonObject();
        if (item.Reference != null)
            value["$ref"] = parents[item.Reference];
        else if (item.Fields.Length != 0)
        {
            parents.Add(item.Type, path);
            value = ObjectSchema(item.Fields, path, parents);
            parents.Remove(item.Type);
        }
        else if (item.Element != null)
        {
            if (item.Key == null)
            {
                value["type"] = "array";
                value["items"] = Describe(item.Element, path + "/items", parents);
            }
            else
            {
                value["type"] = "object";
                var keys = Describe(item.Key, path + "/propertyNames", parents);
                if (keys["type"]?.GetValue<string>() == "integer")
                    keys["pattern"] = "^-?(0|[1-9][0-9]*)$";
                keys["type"] = "string";
                value["propertyNames"] = keys;
                value["additionalProperties"] = Describe(item.Element, path + "/additionalProperties", parents);
            }
        }
        else if (item.EnumValues.Length != 0)
        {
            var values = new JsonArray();
            foreach (var name in item.EnumValues)
                values.Add(name);
            value["type"] = "string";
            value["enum"] = values;
        }
        else
        {
            var type = item.Type.StartsWith("System.Nullable`1[", StringComparison.Ordinal)
                ? item.Type[(item.Type.IndexOf('[') + 1)..^1] : item.Type;
            value["type"] = type switch
            {
                "System.Boolean" => "boolean",
                "System.Byte" or "System.SByte" or "System.Int16" or "System.UInt16" or "System.Int32"
                    or "System.UInt32" or "System.Int64" or "System.UInt64" => "integer",
                "System.Single" or "System.Double" or "System.Decimal" => "number",
                "System.Guid" or "System.Char" or "System.String" or "System.DateTime" or "System.TimeSpan"
                    or "System.DateTimeOffset" or "System.DateOnly" or "System.TimeOnly" or "System.Uri" => "string",
                _ => throw new NotSupportedException($"当前工具不支持类型 {type}。")
            };
            if (type == "System.Guid")
                value["format"] = "uuid";
            if (type is "System.DateTime" or "System.DateTimeOffset")
                value["format"] = "date-time";
        }
        return item.IsNullable
            ? new JsonObject { ["anyOf"] = new JsonArray(value, new JsonObject { ["type"] = "null" }) }
            : value;
    }

    /// <summary>
    /// 从生成器登记结果读取一次声明，不保存代理工厂。
    /// </summary>
    /// <param name="id">已允许的操作标识。</param>
    private sealed class Selection(string id) : IPluginBindingRegistry
    {
        internal PluginCapabilityInfo? Operation { get; private set; }

        /// <summary>
        /// 仅接受匹配的唯一操作。
        /// </summary>
        /// <typeparam name="TContract">公开的能力接口。</typeparam>
        /// <param name="create">生成的代理工厂，不在发现时调用。</param>
        /// <param name="operations">来自生成器的正式操作声明。</param>
        public void Register<TContract>(Func<ICapabilityDispatcher, string?, TContract> create,
            params PluginCapabilityInfo[] operations) where TContract : class
        {
            foreach (var operation in operations)
                if (operation.Id == id)
                    Operation = Operation == null ? operation : throw new InvalidOperationException("操作标识冲突。");
        }
    }
}
