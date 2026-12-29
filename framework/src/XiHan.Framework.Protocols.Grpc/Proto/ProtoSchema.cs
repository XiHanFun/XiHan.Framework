// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Grpc.Proto;

/// <summary>
/// 把操作的 JSON Schema映射为 protobuf 消息描述
/// </summary>
/// <remarks>
/// draft 2020-12，<c>Kernel.Generators</c> 的产出形态。字段号按 <c>properties</c> 的声明顺序从 1 起分配。映射：<c>string</c> → string（<c>contentEncoding: base64</c> → bytes）；<c>boolean</c> → bool；<c>integer</c> 按 <c>format</c> int32 / int64，没有格式按十进制文本；<c>number</c> 按 <c>format</c> float / double，decimal 与没有格式按十进制文本；<c>array</c> → repeated（元素不能再是数组或映射）；带 <c>additionalProperties</c> 的 <c>object</c> → map&lt;string, T&gt;；<c>$ref</c> 到对象定义 → 嵌套消息（<c>$defs</c>），到标量定义（字符串枚举）→ 按该标量映射，不建消息；可空（<c>type</c> 含 <c>null</c> 或 <c>anyOf</c> 含 null）→ optional；没有约束的 Schema → JSON 文本
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class ProtoSchema
{
    /// <summary>
    /// <c>$defs</c> 引用的前缀
    /// </summary>
    private const string DefinitionPrefix = "#/$defs/";

    /// <summary>
    /// 标量定义互相引用时允许的最大跳数（防环）
    /// </summary>
    private const int MaxReferenceDepth = 16;

    /// <summary>
    /// 从 Schema 文本建根消息（名字取 <c>title</c>）
    /// </summary>
    /// <remarks>
    /// <c>$defs</c> 里的对象定义成为嵌套消息，其余定义在引用处按标量展开。不能映射时抛出 <see cref="ProtoException"/>
    /// </remarks>
    /// <param name="schema">操作请求或响应的 JSON Schema 文本</param>
    /// <returns>根消息的描述，嵌套消息已一并填好</returns>
    public static ProtoMessage FromJsonSchema(string schema)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(schema);
        }
        catch (JsonException exception)
        {
            throw new ProtoException("The schema is not valid JSON.", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            // 布尔形式的 Schema 等没有字段可映射
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new ProtoException("The schema must be a JSON object.");
            }

            // 先为每个对象定义建空消息再填字段：定义之间可以互相引用，甚至递归；不是对象的定义（字符串枚举这类标量）不建消息
            var definitions = new Definitions();
            var hasDefinitions = root.TryGetProperty("$defs", out var definitionElements) && definitionElements.ValueKind == JsonValueKind.Object;
            if (hasDefinitions)
            {
                foreach (var definition in definitionElements.EnumerateObject())
                {
                    if (IsMessageSchema(definition.Value))
                    {
                        definitions.Messages[definition.Name] = new ProtoMessage(definition.Name);
                    }
                    else
                    {
                        definitions.Scalars[definition.Name] = definition.Value;
                    }
                }
            }

            // 根消息的名字取 title，没有时用固定的 Message
            var name = root.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(title.GetString()) ? title.GetString()! : "Message";
            // 根与定义在 .proto 里同处一个命名空间，重名会互相覆盖
            if (definitions.Messages.ContainsKey(name))
            {
                throw new ProtoException($"The root message '{name}' collides with a definition of the same name.");
            }

            // 空消息都建好之后再填字段，引用才总能找到对方
            var message = new ProtoMessage(name);
            if (hasDefinitions)
            {
                foreach (var definition in definitionElements.EnumerateObject())
                {
                    if (definitions.Messages.TryGetValue(definition.Name, out var nested))
                    {
                        Fill(nested, definition.Value, definitions);
                    }
                }
            }

            Fill(message, root, definitions);
            return message;
        }
    }

    /// <summary>
    /// 一个定义是否对象定义（带 <c>properties</c>）：是则成为消息，否则在引用处按标量展开
    /// </summary>
    /// <param name="schema">一个定义的 Schema</param>
    /// <returns>是对象定义为真</returns>
    private static bool IsMessageSchema(JsonElement schema)
        => schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object;

    /// <summary>
    /// 以对象 Schema 的 <c>properties</c> 填消息字段
    /// </summary>
    /// <param name="message">要填的消息</param>
    /// <param name="schema">对象 Schema</param>
    /// <param name="definitions"><c>$defs</c> 里的定义</param>
    private static void Fill(ProtoMessage message, JsonElement schema, Definitions definitions)
    {
        var (type, _, node) = Classify(schema, message.Name, definitions);
        // 没有 properties 的 Schema 变不成消息
        if (type != "object" || !node.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
        {
            throw new ProtoException($"Schema '{message.Name}' must be an object with properties to become a protobuf message.");
        }

        // 字段号从 1 起按属性的次序分配，调整属性次序会改变线格式
        var fields = new List<ProtoField>();
        var number = 1;
        foreach (var property in properties.EnumerateObject())
        {
            fields.Add(FieldOf(number++, property.Name, property.Value, definitions, message.Name + "." + property.Name));
        }

        message.Complete(fields);
    }

    /// <summary>
    /// 一个属性 → 一个字段
    /// </summary>
    /// <remarks>
    /// 数组成重复字段，带 <c>additionalProperties</c> 的对象成映射字段，其余按可空性成 optional 或单值字段
    /// </remarks>
    /// <param name="number">字段号，从 1 起</param>
    /// <param name="jsonName">JSON 属性名</param>
    /// <param name="schema">属性的 Schema</param>
    /// <param name="definitions"><c>$defs</c> 里的定义</param>
    /// <param name="path">属性路径，用在错误消息里</param>
    /// <returns>字段描述</returns>
    private static ProtoField FieldOf(int number, string jsonName, JsonElement schema, Definitions definitions, string path)
    {
        var (type, nullable, node) = Classify(schema, path, definitions);
        // 先看是不是数组或映射，都不是才按单值处理
        switch (type)
        {
            case "array":
                if (!node.TryGetProperty("items", out var items))
                {
                    throw new ProtoException($"'{path}': an array schema needs 'items'.");
                }

                return new ProtoField(number, jsonName, ElementOf(items, definitions, path + "[]"), ProtoCardinality.Repeated);
            case "object" when node.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.Object:
                return new ProtoField(number, jsonName, ElementOf(additional, definitions, path + "{}"), ProtoCardinality.Map);
            default:
                // 可空的单值用 optional：缺席与默认值才分得开
                return new ProtoField(number, jsonName, ValueOf(type, node, definitions, path), nullable ? ProtoCardinality.Optional : ProtoCardinality.Singular);
        }
    }

    /// <summary>
    /// 数组元素或映射值的类型
    /// </summary>
    /// <remarks>
    /// protobuf 没有嵌套的 repeated / map，这里只接受标量与消息
    /// </remarks>
    /// <param name="schema">元素或映射值的 Schema</param>
    /// <param name="definitions"><c>$defs</c> 里的定义</param>
    /// <param name="path">属性路径，用在错误消息里</param>
    /// <returns>元素的类型</returns>
    private static ProtoValueType ElementOf(JsonElement schema, Definitions definitions, string path)
    {
        var (type, _, node) = Classify(schema, path, definitions);
        // 数组的数组、数组里的映射都要先包成一个类型才表达得了
        if (type == "array")
        {
            throw new ProtoException($"'{path}': nested arrays are not representable in protobuf; wrap the inner array in a type.");
        }

        if (type == "object" && node.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.Object)
        {
            throw new ProtoException($"'{path}': maps inside arrays or maps are not representable in protobuf; wrap the map in a type.");
        }

        return ValueOf(type, node, definitions, path);
    }

    /// <summary>
    /// 标量或消息的类型
    /// </summary>
    /// <param name="type">归类得到的主类型</param>
    /// <param name="node">归类得到的有效节点</param>
    /// <param name="definitions"><c>$defs</c> 里的定义</param>
    /// <param name="path">属性路径，用在错误消息里</param>
    /// <returns>字段值的类型</returns>
    private static ProtoValueType ValueOf(string type, JsonElement node, Definitions definitions, string path)
    {
        // 逐种对应：整数与浮点按 format 选宽度，没有写宽度的用文本传输以免丢精度
        switch (type)
        {
            case "ref":
                // Classify 只把指向对象定义的 $ref 归为 ref，这里一定能取到消息
                return ProtoValueType.Of(definitions.Messages[node.GetProperty("$ref").GetString()![DefinitionPrefix.Length..]]);
            case "string":
                return ProtoValueType.Scalar(node.TryGetProperty("contentEncoding", out var encoding) && string.Equals(encoding.GetString(), "base64", StringComparison.Ordinal) ? ProtoKind.Bytes : ProtoKind.Text);
            case "boolean":
                return ProtoValueType.Scalar(ProtoKind.Bool);
            case "integer":
                return ProtoValueType.Scalar(FormatOf(node) switch
                {
                    "int32" => ProtoKind.Varint32,
                    "int64" => ProtoKind.Varint64,
                    _ => ProtoKind.TextNumber,
                });
            case "number":
                return ProtoValueType.Scalar(FormatOf(node) switch
                {
                    "float" => ProtoKind.Fixed32,
                    "double" => ProtoKind.Fixed64,
                    _ => ProtoKind.TextNumber,
                });
            case "object":
                // 内联对象没有名字，没法成为消息
                if (node.TryGetProperty("properties", out _))
                {
                    throw new ProtoException($"'{path}': inline object schemas are not supported; the generator puts nested types in $defs.");
                }

                // 没有声明属性的对象形状不定：整段 JSON 当文本传输
                return ProtoValueType.Scalar(ProtoKind.Json);
            case "any":
            case "null":
                return ProtoValueType.Scalar(ProtoKind.Json);
            default:
                throw new ProtoException($"'{path}': schema type '{type}' is not supported.");
        }
    }

    /// <summary>
    /// Schema 的 <c>format</c>
    /// </summary>
    /// <param name="node">Schema 节点</param>
    /// <returns><c>format</c> 的值；没有时为 <see langword="null"/></returns>
    private static string? FormatOf(JsonElement node) => node.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.String ? format.GetString() : null;

    /// <summary>
    /// 归类一个 Schema 节点
    /// </summary>
    /// <remarks>
    /// 主类型（<c>ref</c> / <c>any</c> / JSON Schema 类型名）、是否可空、有效节点（<c>anyOf</c> 展开后的非 null 分支）。<c>$ref</c> 指向对象定义时归为 <c>ref</c>；指向标量定义（字符串枚举）时在此展开为该定义的归类，字段按其标量映射
    /// </remarks>
    /// <param name="schema">要归类的 Schema 节点</param>
    /// <param name="path">属性路径，用在错误消息里</param>
    /// <param name="definitions"><c>$defs</c> 里的定义</param>
    /// <param name="depth">已经展开的标量引用层数</param>
    /// <returns>主类型、是否可空、有效节点</returns>
    private static (string Type, bool Nullable, JsonElement Node) Classify(JsonElement schema, string path, Definitions definitions, int depth = 0)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            throw new ProtoException($"'{path}': the schema must be an object.");
        }

        if (schema.TryGetProperty("anyOf", out var anyOf) && anyOf.ValueKind == JsonValueKind.Array)
        {
            // 只支持"某类型或 null"的 anyOf：多于一个非 null 分支没有对应的 protobuf 形态
            JsonElement? branch = null;
            var nullable = false;
            foreach (var option in anyOf.EnumerateArray())
            {
                // null 分支只表示可空，不参与归类
                if (option.ValueKind == JsonValueKind.Object && option.TryGetProperty("type", out var optionType) && optionType.ValueKind == JsonValueKind.String && string.Equals(optionType.GetString(), "null", StringComparison.Ordinal))
                {
                    nullable = true;
                    continue;
                }

                // 已经有一个非 null 分支：再来一个就是真正的联合类型
                if (branch is not null)
                {
                    throw new ProtoException($"'{path}': anyOf with more than one non-null branch is not supported.");
                }

                branch = option;
            }

            // 所有分支都是 null：没有值的类型可用
            if (branch is null)
            {
                throw new ProtoException($"'{path}': anyOf has no non-null branch.");
            }

            // 归类剩下的那个分支，可空性叠加上去
            var inner = Classify(branch.Value, path, definitions, depth);
            return (inner.Type, inner.Nullable || nullable, inner.Node);
        }

        // 引用：指向对象定义的成为消息，指向标量定义的就地展开
        if (schema.TryGetProperty("$ref", out var reference))
        {
            var text = reference.GetString() ?? string.Empty;
            var name = text.StartsWith(DefinitionPrefix, StringComparison.Ordinal) ? text[DefinitionPrefix.Length..] : null;
            if (name is not null && definitions.Messages.ContainsKey(name))
            {
                return ("ref", false, schema);
            }

            if (name is not null && definitions.Scalars.TryGetValue(name, out var scalar))
            {
                // 标量定义之间互相引用会绕圈：超过上限即失败
                if (depth >= MaxReferenceDepth)
                {
                    throw new ProtoException($"'{path}': reference '{text}' is nested too deeply or forms a cycle.");
                }

                return Classify(scalar, path, definitions, depth + 1);
            }

            throw new ProtoException($"'{path}': reference '{text}' does not point to a definition in $defs.");
        }

        // 没有写 type：任意 JSON 值
        if (!schema.TryGetProperty("type", out var type))
        {
            return ("any", false, schema);
        }

        // type 是单个名字：不可空
        if (type.ValueKind == JsonValueKind.String)
        {
            return (type.GetString()!, false, schema);
        }

        // type 是数组：除 null 之外只能有一个类型
        if (type.ValueKind == JsonValueKind.Array)
        {
            string? primary = null;
            var nullable = false;
            foreach (var candidate in type.EnumerateArray())
            {
                var name = candidate.GetString();
                if (string.Equals(name, "null", StringComparison.Ordinal))
                {
                    nullable = true;
                }
                else if (primary is null)
                {
                    primary = name;
                }
                else
                {
                    // 第二个非 null 类型：protobuf 没有对应的联合写法
                    throw new ProtoException($"'{path}': a type union of '{primary}' and '{name}' is not representable in protobuf.");
                }
            }

            // 只写了 null 的类型归为 null，同样按任意 JSON 传输
            return (primary ?? "null", nullable, schema);
        }

        throw new ProtoException($"'{path}': 'type' must be a string or an array of strings.");
    }

    /// <summary>
    /// <c>$defs</c> 的两类定义
    /// </summary>
    /// <remarks>
    /// 对象定义（成为嵌套消息）与标量定义（字符串枚举等，在引用处展开）
    /// </remarks>
    private sealed class Definitions
    {
        /// <summary>
        /// 对象定义名 → 消息
        /// </summary>
        public Dictionary<string, ProtoMessage> Messages { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// 标量定义名 → 定义节点
        /// </summary>
        public Dictionary<string, JsonElement> Scalars { get; } = new(StringComparer.Ordinal);
    }
}
