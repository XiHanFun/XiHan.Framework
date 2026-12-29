// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 开关打开时写不出的字符串转换器
/// </summary>
/// <remarks>
/// 让同一个响应首次调用写得出、幂等回放时写不出（ADR-0357）；只有 <see cref="FlakyReply"/> 用它，读取不受开关影响
/// </remarks>
internal sealed class FlakyTextConverter : JsonConverter<string>
{
    /// <summary>
    /// 打开后写出即抛出
    /// </summary>
    public static bool Broken { get; set; }

    /// <inheritdoc />
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.GetString() ?? throw new JsonException("The flaky text must be a string.");

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (Broken)
        {
            throw new InvalidOperationException("The flaky text cannot be written now.");
        }

        writer.WriteStringValue(value);
    }
}
