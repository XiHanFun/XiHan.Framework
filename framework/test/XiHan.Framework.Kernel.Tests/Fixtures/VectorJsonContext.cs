// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 载荷向量的请求类型与任意 JSON 的源生成序列化上下文
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(VectorOrder))]
[JsonSerializable(typeof(VectorProfile))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(RatioResponse))]
internal sealed partial class VectorJsonContext : JsonSerializerContext;
