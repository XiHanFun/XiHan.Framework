// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;
using XiHan.Framework.Persistence.Conformance.Fixtures;

namespace XiHan.Framework.Messaging.InMemory.Tests;

/// <summary>
/// 套件领域事件的源生成序列化上下文（camelCase）
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ConformanceEvent))]
internal sealed partial class ConformanceEventJsonContext : JsonSerializerContext;
