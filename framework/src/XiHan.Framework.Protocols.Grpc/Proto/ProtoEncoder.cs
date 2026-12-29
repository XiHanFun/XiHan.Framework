// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Grpc.Proto;

/// <summary>
/// 按消息描述把 JSON 对象编码为 protobuf 线格式
/// </summary>
/// <remarks>
/// JSON 里的 <c>null</c> 与描述里没有的属性不上线；非空值都写出（含 proto3 默认值）；repeated 的数值与布尔打包写出；映射写成 <c>{1: key, 2: value}</c> 的条目。值与 Schema 不符时抛出 <see cref="ProtoException"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class ProtoEncoder
{
    /// <summary>
    /// varint 线类型
    /// </summary>
    private const uint WireVarint = 0;

    /// <summary>
    /// fixed64 线类型
    /// </summary>
    private const uint WireFixed64 = 1;

    /// <summary>
    /// 长度前缀线类型
    /// </summary>
    private const uint WireLengthDelimited = 2;

    /// <summary>
    /// fixed32 线类型
    /// </summary>
    private const uint WireFixed32 = 5;

    /// <summary>
    /// 编码一个消息
    /// </summary>
    /// <param name="message">消息描述</param>
    /// <param name="value">要编码的 JSON 对象</param>
    /// <param name="output">写出 protobuf 字节的缓冲区</param>
    public static void Encode(ProtoMessage message, JsonElement value, IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(output);
        // 消息只能由 JSON 对象表示：响应不是对象即与 Schema 不符
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ProtoException($"Message '{message.Name}' requires a JSON object but the value is {value.ValueKind}.");
        }

        // 按 JSON 属性的次序写，protobuf 不要求字段有序
        foreach (var property in value.EnumerateObject())
        {
            // 描述里没有的属性与 null 都不上线：protobuf 没有"显式 null"，缺席就是 null
            if (!message.TryGetField(property.Name, out var field) || property.Value.ValueKind == JsonValueKind.Null)
            {
                continue;
            }

            WriteField(field, property.Value, output, message.Name + "." + property.Name);
        }
    }

    /// <summary>
    /// 编码一个字段：按基数分派
    /// </summary>
    /// <param name="field">字段描述</param>
    /// <param name="value">字段的 JSON 值</param>
    /// <param name="output">写出 protobuf 字节的缓冲区</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    private static void WriteField(ProtoField field, JsonElement value, IBufferWriter<byte> output, string path)
    {
        // 重复字段写成打包或逐个带标签的值，映射写成一组条目消息，其余写成单值
        switch (field.Cardinality)
        {
            case ProtoCardinality.Repeated:
                if (value.ValueKind != JsonValueKind.Array)
                {
                    throw new ProtoException($"'{path}' must be a JSON array.");
                }

                if (field.Value.IsPackable)
                {
                    // 打包：所有元素的载荷连在一起，作为一个长度前缀字段写出
                    var packed = new ArrayBufferWriter<byte>();
                    foreach (var item in value.EnumerateArray())
                    {
                        // protobuf 的列表装不下 null：跳过这一项
                        if (item.ValueKind != JsonValueKind.Null)
                        {
                            WriteScalarPayload(field.Value, item, packed, path);
                        }
                    }

                    // 没有元素就不写这个字段，缺席即空列表
                    if (packed.WrittenCount > 0)
                    {
                        WriteTag(output, field.Number, WireLengthDelimited);
                        WriteLengthDelimited(output, packed.WrittenSpan);
                    }
                }
                else
                {
                    // 不可打包的类型（文本、字节、消息）每个元素各带一次标签
                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Null)
                        {
                            WriteValue(field.Number, field.Value, item, output, path);
                        }
                    }
                }

                break;
            case ProtoCardinality.Map:
                if (value.ValueKind != JsonValueKind.Object)
                {
                    throw new ProtoException($"'{path}' must be a JSON object.");
                }

                foreach (var entry in value.EnumerateObject())
                {
                    // 每个条目是一条嵌套消息：1 = 键（字符串），2 = 值；null 值的条目只带键
                    var buffer = new ArrayBufferWriter<byte>();
                    WriteTag(buffer, 1, WireLengthDelimited);
                    WriteLengthDelimited(buffer, Encoding.UTF8.GetBytes(entry.Name));
                    if (entry.Value.ValueKind != JsonValueKind.Null)
                    {
                        WriteValue(2, field.Value, entry.Value, buffer, path + "." + entry.Name);
                    }

                    WriteTag(output, field.Number, WireLengthDelimited);
                    WriteLengthDelimited(output, buffer.WrittenSpan);
                }

                break;
            default:
                WriteValue(field.Number, field.Value, value, output, path);
                break;
        }
    }

    /// <summary>
    /// 写一个带标签的值
    /// </summary>
    /// <param name="number">字段号</param>
    /// <param name="type">值的类型</param>
    /// <param name="value">字段的 JSON 值</param>
    /// <param name="output">写出 protobuf 字节的缓冲区</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    private static void WriteValue(int number, ProtoValueType type, JsonElement value, IBufferWriter<byte> output, string path)
    {
        // 先写标签再写载荷：标量定长或 varint，其余都是长度前缀
        switch (type.Kind)
        {
            case ProtoKind.Bool:
            case ProtoKind.Varint32:
            case ProtoKind.Varint64:
                WriteTag(output, number, WireVarint);
                WriteScalarPayload(type, value, output, path);
                break;
            case ProtoKind.Fixed64:
                WriteTag(output, number, WireFixed64);
                WriteScalarPayload(type, value, output, path);
                break;
            case ProtoKind.Fixed32:
                WriteTag(output, number, WireFixed32);
                WriteScalarPayload(type, value, output, path);
                break;
            case ProtoKind.Text:
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw new ProtoException($"'{path}' must be a JSON string.");
                }

                WriteTag(output, number, WireLengthDelimited);
                WriteLengthDelimited(output, Encoding.UTF8.GetBytes(value.GetString()!));
                break;
            case ProtoKind.Bytes:
                // 字节数组在 JSON 里是 base64 文本，解不开即与 Schema 不符
                if (value.ValueKind != JsonValueKind.String || !value.TryGetBytesFromBase64(out var bytes))
                {
                    throw new ProtoException($"'{path}' must be a base64 string.");
                }

                WriteTag(output, number, WireLengthDelimited);
                WriteLengthDelimited(output, bytes);
                break;
            case ProtoKind.TextNumber:
                // 十进制文本：JSON 数字原样上线；允许字符串形式的数字（序列化上下文可能把 decimal 写成字符串）
                if (value.ValueKind is not (JsonValueKind.Number or JsonValueKind.String))
                {
                    throw new ProtoException($"'{path}' must be a JSON number.");
                }

                var digits = value.ValueKind == JsonValueKind.Number ? value.GetRawText() : NumberText(value.GetString()!, path);
                WriteTag(output, number, WireLengthDelimited);
                WriteLengthDelimited(output, Encoding.UTF8.GetBytes(digits));
                break;
            case ProtoKind.Json:
                WriteTag(output, number, WireLengthDelimited);
                WriteLengthDelimited(output, Encoding.UTF8.GetBytes(value.GetRawText()));
                break;
            case ProtoKind.Message:
                // 嵌套消息要先编码完才知道长度，用单独的缓冲区攒好再写
                var nested = new ArrayBufferWriter<byte>();
                Encode(type.Message!, value, nested);
                WriteTag(output, number, WireLengthDelimited);
                WriteLengthDelimited(output, nested.WrittenSpan);
                break;
            default:
                throw new InvalidOperationException($"Unknown proto kind '{type.Kind}'.");
        }
    }

    /// <summary>
    /// 核对字符串写的是一个 JSON 数字，返回数字的原文
    /// </summary>
    /// <remarks>
    /// 接收端只认 JSON 数字：不是数字的在写出之前就拒绝，不等对方解码时才失败
    /// </remarks>
    /// <param name="text">字符串的内容</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    /// <returns>数字的原文，不带两端空白</returns>
    private static string NumberText(string text, string path)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            // 是合法 JSON 但不是数字，例如对象或布尔，走末尾的失败
            if (document.RootElement.ValueKind == JsonValueKind.Number)
            {
                return document.RootElement.GetRawText();
            }
        }
        catch (JsonException)
        {
            // 连 JSON 都不是（普通文本、空串、NaN）：同样走末尾的失败
        }

        throw new ProtoException($"'{path}' must be a JSON number.");
    }

    /// <summary>
    /// 写可打包标量的载荷（不带标签）：varint、fixed32 或 fixed64
    /// </summary>
    /// <param name="type">值的类型</param>
    /// <param name="value">字段的 JSON 值</param>
    /// <param name="output">写出 protobuf 字节的缓冲区</param>
    /// <param name="path">字段路径，用在错误消息里</param>
    private static void WriteScalarPayload(ProtoValueType type, JsonElement value, IBufferWriter<byte> output, string path)
    {
        // 每种类型先核对 JSON 值的种类与范围，再写出载荷
        switch (type.Kind)
        {
            case ProtoKind.Bool:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw new ProtoException($"'{path}' must be a JSON boolean.");
                }

                WriteVarint(output, value.ValueKind == JsonValueKind.True ? 1UL : 0UL);
                break;
            case ProtoKind.Varint32:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var int32))
                {
                    throw new ProtoException($"'{path}' must be a 32-bit integer.");
                }

                // 负数按 int64 的补码写成 10 字节 varint，与 protobuf 的 int32 一致
                WriteVarint(output, unchecked((ulong)(long)int32));
                break;
            case ProtoKind.Varint64:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var int64))
                {
                    throw new ProtoException($"'{path}' must be a 64-bit integer.");
                }

                WriteVarint(output, unchecked((ulong)int64));
                break;
            case ProtoKind.Fixed32:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out var single))
                {
                    throw new ProtoException($"'{path}' must be a number.");
                }

                // 浮点数按位写成小端定长整数
                BinaryPrimitives.WriteUInt32LittleEndian(output.GetSpan(sizeof(uint)), BitConverter.SingleToUInt32Bits(single));
                output.Advance(sizeof(uint));
                break;
            case ProtoKind.Fixed64:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var @double))
                {
                    throw new ProtoException($"'{path}' must be a number.");
                }

                BinaryPrimitives.WriteUInt64LittleEndian(output.GetSpan(sizeof(ulong)), BitConverter.DoubleToUInt64Bits(@double));
                output.Advance(sizeof(ulong));
                break;
            default:
                throw new InvalidOperationException($"Proto kind '{type.Kind}' has no scalar payload.");
        }
    }

    /// <summary>
    /// 写字段标签：<c>(字段号 &lt;&lt; 3) | 线类型</c> 的 varint
    /// </summary>
    /// <param name="output">写出 protobuf 字节的缓冲区</param>
    /// <param name="number">字段号</param>
    /// <param name="wireType">线类型</param>
    private static void WriteTag(IBufferWriter<byte> output, int number, uint wireType) => WriteVarint(output, ((ulong)number << 3) | wireType);

    /// <summary>
    /// 写长度前缀与内容
    /// </summary>
    /// <param name="output">写出 protobuf 字节的缓冲区</param>
    /// <param name="data">要写出的内容</param>
    private static void WriteLengthDelimited(IBufferWriter<byte> output, ReadOnlySpan<byte> data)
    {
        WriteVarint(output, (ulong)data.Length);
        data.CopyTo(output.GetSpan(data.Length));
        output.Advance(data.Length);
    }

    /// <summary>
    /// 写 varint（最多 10 字节）
    /// </summary>
    /// <param name="output">写出 protobuf 字节的缓冲区</param>
    /// <param name="value">要写出的无符号值</param>
    private static void WriteVarint(IBufferWriter<byte> output, ulong value)
    {
        var span = output.GetSpan(10);
        var written = 0;
        // 剩余超过 7 位：写低 7 位并把最高位置 1，表示后面还有
        while (value >= 0x80)
        {
            span[written++] = (byte)(value | 0x80);
            value >>= 7;
        }

        span[written++] = (byte)value;
        output.Advance(written);
    }
}
