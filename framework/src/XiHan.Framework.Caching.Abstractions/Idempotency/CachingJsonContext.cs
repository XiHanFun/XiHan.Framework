// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Caching.Abstractions.Idempotency;

/// <summary>
/// <see cref="IdempotencyRecord"/> 的源生成 JSON 上下文
/// </summary>
[JsonSerializable(typeof(IdempotencyRecord))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
internal sealed partial class CachingJsonContext : JsonSerializerContext;
