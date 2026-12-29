// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Scheduling.Abstractions.Events;

/// <summary>
/// 调度事件数据的源生成序列化上下文（AOT 可用）
/// </summary>
[JsonSerializable(typeof(SchedulingEventData))]
[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
internal sealed partial class SchedulingJsonContext : JsonSerializerContext;
