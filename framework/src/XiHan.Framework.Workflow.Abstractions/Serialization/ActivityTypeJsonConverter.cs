// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;

namespace XiHan.Framework.Workflow.Abstractions.Serialization;

/// <summary>
/// <see cref="ActivityType"/> 以字符串序列化
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class ActivityTypeJsonConverter : JsonConverter<ActivityType>
{
    /// <inheritdoc />
    public override ActivityType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString();
        return ActivityType.IsValid(value) ? new ActivityType(value) : throw new JsonException($"Activity type '{value}' is invalid.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, ActivityType value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStringValue(value.Value);
    }
}
