// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Grpc.Proto;

/// <summary>
/// 按消息描述把 protobuf 线格式解码为 JSON 对象
/// </summary>
/// <remarks>
/// 描述里没有的字段号跳过；重复的单值字段取最后一个；repeated 的数值接受打包与不打包两种形式；线类型与描述不符、截断、非法 UTF-8 等抛出 <see cref="ProtoException"/>。线上没有的隐式存在字段按 proto3 语义写出默认值：布尔与数值写零值、重复写空数组、映射写空对象，让契约 Schema 里的 <c>required</c> 在 gRPC 上成立；字符串 / 字节 / 任意 JSON 不补（空串对 date-time、uuid、枚举这类带格式的字符串不是合法值），显式存在（<c>optional</c>）与嵌套消息缺席时不写
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class ProtoDecoder
{
    /// <summary>
    /// 嵌套消息的深度上限（根消息算第 1 层）
    /// </summary>
    /// <remarks>
    /// 与 JSON 请求体的深度上限相同；递归的消息描述配上调用方构造的深层嵌套，超过即 <see cref="ProtoException"/>（ADR-0189）
    /// </remarks>
    public const int MaxDepth = 64;

    /// <summary>
    /// varint 线类型
    /// </summary>
    private const int WireVarint = 0;

    /// <summary>
    /// fixed64 线类型
    /// </summary>
    private const int WireFixed64 = 1;

    /// <summary>
    /// 长度前缀线类型
    /// </summary>
    private const int WireLengthDelimited = 2;

    /// <summary>
    /// fixed32 线类型
    /// </summary>
    private const int WireFixed32 = 5;

    /// <summary>
    /// 解码一个消息，写成 JSON 对象
    /// </summary>
    /// <remarks>
    /// 嵌套超过 <see cref="MaxDepth"/> 层抛出 <see cref="ProtoException"/>
    /// </remarks>
    /// <param name="message">消息描述</param>
    /// <param name="input">消息的 protobuf 字节</param>
    /// <param name="writer">JSON 写入器</param>
    public static void Decode(ProtoMessage message, ReadOnlyMemory<byte> input, Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(writer);
        Decode(message, input, writer, 1);
    }

    /// <summary>
    /// 解码第 <paramref name="depth"/> 层的消息
    /// </summary>
    /// <param name="message">消息描述</param>
    /// <param name="input">消息的 protobuf 字节</param>
    /// <param name="writer">JSON 写入器</param>
    /// <param name="depth">当前层数，根消息为 1</param>
    private static void Decode(ProtoMessage message, ReadOnlyMemory<byte> input, Utf8JsonWriter writer, int depth)
    {
        // 递归的消息描述（树）能嵌套到任意深度：在解析与写出之前判定，不等写 JSON 的那一层以非预期异常失败
        if (depth > MaxDepth)
        {
            throw new ProtoException($"The message nesting exceeds {MaxDepth} levels at '{message.Name}'.");
        }

        // 先把整段字节拆成字段号到值的表，再按描述里的字段逐个写出；描述里没有的字段忽略
        var values = Parse(input);
        writer.WriteStartObject();
        foreach (var field in message.Fields)
        {
            if (!values.TryGetValue(field.Number, out var raws))
            {
                // proto3 隐式存在：线上缺席就是默认值，布尔 / 数值 / 集合照样写出，Schema 的 required 才能在 gRPC 上成立；字符串不补（带格式的空串不合法），显式存在与消息字段缺席即缺席
                WriteAbsent(field, writer);
                continue;
            }

            var path = message.Name + "." + field.JsonName;
            writer.WritePropertyName(field.JsonName);
            // 按基数写出：重复字段写成数组，映射写成对象，其余写成单值
            switch (field.Cardinality)
            {
                case ProtoCardinality.Repeated:
                    writer.WriteStartArray();
                    foreach (var raw in raws)
                    {
                        // 可打包的标量以长度前缀出现时是打包形式，否则是单个元素
                        if (field.Value.IsPackable && raw.WireType == WireLengthDelimited)
                        {
                            WritePacked(field.Value, raw.Bytes, writer, path, depth);
                        }
                        else
                        {
                            WriteValue(field.Value, raw, writer, path, depth);
                        }
                    }

                    writer.WriteEndArray();
                    break;
                case ProtoCardinality.Map:
                    writer.WriteStartObject();
                    foreach (var raw in raws)
                    {
                        WriteMapEntry(field.Value, raw, writer, path, depth);
                    }

                    writer.WriteEndObject();
                    break;
                default:
                    // 单值字段在线上出现多次时以最后一次为准
                    WriteValue(field.Value, raws[^1], writer, path, depth);
                    break;
            }
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// 线上的一个字段值：线类型、varint / fixed 的位，或长度前缀的内容
    /// </summary>
    /// <param name="WireType">线类型</param>
    /// <param name="Bits">varint 或 fixed 的位</param>
    /// <param name="Bytes">长度前缀的内容</param>
    private readonly record struct RawValue(int WireType, ulong Bits, ReadOnlyMemory<byte> Bytes);

    /// <summary>
    /// 把一段消息拆成字段号 → 值列表（保持出现顺序）
    /// </summary>
    /// <remarks>
    /// 分组（已废弃的线类型 3 / 4）不支持
    /// </remarks>
    /// <param name="input">消息的 protobuf 字节</param>
    /// <returns>字段号到它的全部取值</returns>
    private static Dictionary<int, List<RawValue>> Parse(ReadOnlyMemory<byte> input)
    {
        var values = new Dictionary<int, List<RawValue>>();
        var position = 0;
        // 逐个字段读：先读标签，再按线类型读载荷
        while (position < input.Length)
        {
            var tag = ReadVarint(input.Span, ref position);
            // 标签只有 32 位，字段号因此最大 2^29-1：超出的截断后会冒充别的字段，按非法消息拒绝
            if (tag > uint.MaxValue)
            {
                throw new ProtoException("A field tag exceeds 32 bits.");
            }

            // 标签的低 3 位是线类型，其余是字段号
            var number = (int)(tag >> 3);
            var wireType = (int)(tag & 7);
            // 字段号从 1 开始，0 说明字节流不是合法消息
            if (number == 0)
            {
                throw new ProtoException("A field number of zero is not valid.");
            }

            RawValue raw;
            // 线类型决定载荷怎么读；不认识的线类型无法跳过，只能失败
            switch (wireType)
            {
                case WireVarint:
                    raw = new RawValue(wireType, ReadVarint(input.Span, ref position), default);
                    break;
                case WireFixed64:
                    raw = new RawValue(wireType, ReadFixed(input.Span, ref position, sizeof(ulong)), default);
                    break;
                case WireFixed32:
                    raw = new RawValue(wireType, ReadFixed(input.Span, ref position, sizeof(uint)), default);
                    break;
                case WireLengthDelimited:
                    var length = ReadVarint(input.Span, ref position);
                    // 声明的长度超过剩余字节：消息被截断或长度是伪造的
                    if (length > (ulong)(input.Length - position))
                    {
                        throw new ProtoException("A length-delimited field exceeds the message.");
                    }

                    // 只切片不复制，值仍指向原来的输入
                    raw = new RawValue(wireType, 0, input.Slice(position, (int)length));
                    position += (int)length;
                    break;
                default:
                    throw new ProtoException($"Wire type {wireType} is not supported.");
            }

            // 同一字段可以出现多次，按出现次序攒在一起
            if (!values.TryGetValue(number, out var list))
            {
                list = [];
                values[number] = list;
            }

            list.Add(raw);
        }

        return values;
    }

    /// <summary>
    /// 写一个单值
    /// </summary>
    /// <remarks>
    /// <paramref name="depth"/> 是值所在消息的层数，嵌套消息在下一层
    /// </remarks>
    /// <param name="type">值的类型</param>
    /// <param name="raw">线上的原始值</param>
    /// <param name="writer">JSON 写入器</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    /// <param name="depth">值所在消息的层数，根消息为 1</param>
    private static void WriteValue(ProtoValueType type, RawValue raw, Utf8JsonWriter writer, string path, int depth)
    {
        // 每种类型先核对线类型，再把原始位或字节换成 JSON 值
        switch (type.Kind)
        {
            case ProtoKind.Bool:
                Expect(raw, WireVarint, path);
                writer.WriteBooleanValue(raw.Bits != 0);
                break;
            case ProtoKind.Varint32:
                Expect(raw, WireVarint, path);
                // int32 的负数在线上是 64 位补码，截断到 32 位即原值
                writer.WriteNumberValue(unchecked((int)(long)raw.Bits));
                break;
            case ProtoKind.Varint64:
                Expect(raw, WireVarint, path);
                writer.WriteNumberValue(unchecked((long)raw.Bits));
                break;
            case ProtoKind.Fixed32:
                Expect(raw, WireFixed32, path);
                writer.WriteNumberValue(BitConverter.UInt32BitsToSingle((uint)raw.Bits));
                break;
            case ProtoKind.Fixed64:
                Expect(raw, WireFixed64, path);
                writer.WriteNumberValue(BitConverter.UInt64BitsToDouble(raw.Bits));
                break;
            case ProtoKind.Text:
                Expect(raw, WireLengthDelimited, path);
                writer.WriteStringValue(ValidUtf8(raw.Bytes.Span, path));
                break;
            case ProtoKind.Bytes:
                Expect(raw, WireLengthDelimited, path);
                writer.WriteBase64StringValue(raw.Bytes.Span);
                break;
            case ProtoKind.TextNumber:
                Expect(raw, WireLengthDelimited, path);
                // 十进制数字以文本传输：核对是数字后原样写出，不损失精度
                writer.WriteRawValue(ValidJson(Encoding.UTF8.GetString(ValidUtf8(raw.Bytes.Span, path)), JsonValueKind.Number, path));
                break;
            case ProtoKind.Json:
                Expect(raw, WireLengthDelimited, path);
                // 任意 JSON 以文本传输：核对合法后原样写出
                writer.WriteRawValue(ValidJson(Encoding.UTF8.GetString(ValidUtf8(raw.Bytes.Span, path)), null, path));
                break;
            case ProtoKind.Message:
                Expect(raw, WireLengthDelimited, path);
                Decode(type.Message!, raw.Bytes, writer, depth + 1);
                break;
            default:
                throw new InvalidOperationException($"Unknown proto kind '{type.Kind}'.");
        }
    }

    /// <summary>
    /// 写打包的标量序列：varint 连读，或按 4 / 8 字节连读
    /// </summary>
    /// <param name="type">元素的类型</param>
    /// <param name="payload">打包后的全部元素</param>
    /// <param name="writer">JSON 写入器</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    /// <param name="depth">值所在消息的层数，根消息为 1</param>
    private static void WritePacked(ProtoValueType type, ReadOnlyMemory<byte> payload, Utf8JsonWriter writer, string path, int depth)
    {
        var position = 0;
        // 元素首尾相接、没有标签，逐个读到载荷用完为止
        while (position < payload.Length)
        {
            var raw = type.Kind switch
            {
                ProtoKind.Fixed32 => new RawValue(WireFixed32, ReadFixed(payload.Span, ref position, sizeof(uint)), default),
                ProtoKind.Fixed64 => new RawValue(WireFixed64, ReadFixed(payload.Span, ref position, sizeof(ulong)), default),
                _ => new RawValue(WireVarint, ReadVarint(payload.Span, ref position), default),
            };
            WriteValue(type, raw, writer, path, depth);
        }
    }

    /// <summary>
    /// 写一个映射条目
    /// </summary>
    /// <remarks>
    /// 条目消息里 1 是键、2 是值；缺键按空串，缺值按类型默认值
    /// </remarks>
    /// <param name="valueType">映射值的类型</param>
    /// <param name="raw">条目在线上的原始值</param>
    /// <param name="writer">JSON 写入器</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    /// <param name="depth">映射所在消息的层数，根消息为 1</param>
    private static void WriteMapEntry(ProtoValueType valueType, RawValue raw, Utf8JsonWriter writer, string path, int depth)
    {
        // 条目本身是一条嵌套消息，先拆成键与值
        Expect(raw, WireLengthDelimited, path);
        var entry = Parse(raw.Bytes);
        var key = entry.TryGetValue(1, out var keys) ? keys[^1] : new RawValue(WireLengthDelimited, 0, ReadOnlyMemory<byte>.Empty);
        Expect(key, WireLengthDelimited, path + ".key");
        writer.WritePropertyName(ValidUtf8(key.Bytes.Span, path + ".key"));
        // 有值按类型写出，没有值写该类型的默认值
        if (entry.TryGetValue(2, out var values))
        {
            WriteValue(valueType, values[^1], writer, path + ".value", depth);
        }
        else
        {
            WriteDefault(valueType, writer);
        }
    }

    /// <summary>
    /// 线上缺席的字段
    /// </summary>
    /// <remarks>
    /// 单值的布尔与数值写 proto3 默认值，重复写空数组，映射写空对象；字符串、字节、任意 JSON、消息与 <c>optional</c> 不写
    /// </remarks>
    /// <param name="field">字段描述</param>
    /// <param name="writer">JSON 写入器</param>
    private static void WriteAbsent(ProtoField field, Utf8JsonWriter writer)
    {
        // 只有「缺席等于默认值」的字段才补写
        switch (field.Cardinality)
        {
            case ProtoCardinality.Singular when field.Value.Kind is ProtoKind.Bool or ProtoKind.Varint32 or ProtoKind.Varint64 or ProtoKind.Fixed32 or ProtoKind.Fixed64 or ProtoKind.TextNumber:
                writer.WritePropertyName(field.JsonName);
                WriteDefault(field.Value, writer);
                break;
            case ProtoCardinality.Repeated:
                writer.WritePropertyName(field.JsonName);
                writer.WriteStartArray();
                writer.WriteEndArray();
                break;
            case ProtoCardinality.Map:
                writer.WritePropertyName(field.JsonName);
                writer.WriteStartObject();
                writer.WriteEndObject();
                break;
            // 其余字段缺席就是没有这个属性
            default:
                break;
        }
    }

    /// <summary>
    /// 类型的 proto3 默认值
    /// </summary>
    /// <param name="type">值的类型</param>
    /// <param name="writer">JSON 写入器</param>
    private static void WriteDefault(ProtoValueType type, Utf8JsonWriter writer)
    {
        // 按种类写：布尔为假、数值为 0、文本为空串、任意 JSON 为 null、消息为空对象
        switch (type.Kind)
        {
            case ProtoKind.Bool:
                writer.WriteBooleanValue(false);
                break;
            case ProtoKind.Varint32:
            case ProtoKind.Varint64:
            case ProtoKind.Fixed32:
            case ProtoKind.Fixed64:
            case ProtoKind.TextNumber:
                writer.WriteNumberValue(0);
                break;
            case ProtoKind.Text:
            case ProtoKind.Bytes:
                writer.WriteStringValue(string.Empty);
                break;
            case ProtoKind.Json:
                writer.WriteNullValue();
                break;
            default:
                writer.WriteStartObject();
                writer.WriteEndObject();
                break;
        }
    }

    /// <summary>
    /// 线类型必须与描述一致
    /// </summary>
    /// <param name="raw">线上的原始值</param>
    /// <param name="wireType">描述要求的线类型</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    private static void Expect(RawValue raw, int wireType, string path)
    {
        // 线类型不同说明双方的 .proto 不一致，读下去只会得到错误的值
        if (raw.WireType != wireType)
        {
            throw new ProtoException($"'{path}' has wire type {raw.WireType} but the schema expects {wireType}.");
        }
    }

    /// <summary>
    /// 校验 UTF-8
    /// </summary>
    /// <param name="bytes">文本的字节</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    /// <returns>原样返回合法的字节</returns>
    private static ReadOnlySpan<byte> ValidUtf8(ReadOnlySpan<byte> bytes, string path)
    {
        // 先判定再写出：不让非法字节混进 JSON
        if (!Utf8.IsValid(bytes))
        {
            throw new ProtoException($"'{path}' is not valid UTF-8.");
        }

        return bytes;
    }

    /// <summary>
    /// 文本必须是合法 JSON（可限定种类），返回原文供原样写出
    /// </summary>
    /// <param name="text">JSON 文本</param>
    /// <param name="kind">要求的 JSON 种类；为 <see langword="null"/> 时不限</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    /// <returns>原样返回合法的文本</returns>
    private static string ValidJson(string text, JsonValueKind? kind, string path)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            // 是合法 JSON 但种类不对，例如数字字段里写了对象
            if (kind is { } expected && document.RootElement.ValueKind != expected)
            {
                throw new ProtoException($"'{path}' must be a JSON {expected} but is {document.RootElement.ValueKind}.");
            }
        }
        catch (JsonException exception)
        {
            // 文本本身不是 JSON
            throw new ProtoException($"'{path}' is not valid JSON.", exception);
        }

        return text;
    }

    /// <summary>
    /// 读 varint（最多 10 字节）
    /// </summary>
    /// <param name="input">整段字节</param>
    /// <param name="position">读取位置，读完后移到下一个字节</param>
    /// <returns>读出的 64 位值</returns>
    private static ulong ReadVarint(ReadOnlySpan<byte> input, ref int position)
    {
        ulong result = 0;
        // 每个字节带 7 位数据、从低位到高位，最高位表示后面还有
        for (var shift = 0; shift < 64; shift += 7)
        {
            // 还没读到结尾字节输入就没了：消息被截断
            if (position >= input.Length)
            {
                throw new ProtoException("The message ends inside a varint.");
            }

            var current = input[position++];
            result |= (ulong)(current & 0x7F) << shift;
            // 最高位为 0：这是最后一个字节
            if ((current & 0x80) == 0)
            {
                return result;
            }
        }

        throw new ProtoException("A varint is longer than 10 bytes.");
    }

    /// <summary>
    /// 读小端定长整数（4 或 8 字节）
    /// </summary>
    /// <param name="input">整段字节</param>
    /// <param name="position">读取位置，读完后移到下一个字节</param>
    /// <param name="size">字节数，4 或 8</param>
    /// <returns>读出的无符号值，4 字节时高 32 位为 0</returns>
    private static ulong ReadFixed(ReadOnlySpan<byte> input, ref int position, int size)
    {
        // 剩余字节不够：消息被截断
        if (position + size > input.Length)
        {
            throw new ProtoException("The message ends inside a fixed-size field.");
        }

        var value = size == sizeof(ulong)
            ? BinaryPrimitives.ReadUInt64LittleEndian(input.Slice(position, size))
            : BinaryPrimitives.ReadUInt32LittleEndian(input.Slice(position, size));
        position += size;
        return value;
    }
}
