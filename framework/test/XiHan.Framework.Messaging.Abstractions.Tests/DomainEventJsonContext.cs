// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Messaging.Abstractions.Tests;

/// <summary>
/// 测试事件的源生成序列化上下文（camelCase）
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(OrderCreatedEvent))]
[JsonSerializable(typeof(OrderShippedEvent))]
internal sealed partial class DomainEventJsonContext : JsonSerializerContext;
