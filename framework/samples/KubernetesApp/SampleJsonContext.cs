// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;
using KubernetesApp.Endpoints;

namespace KubernetesApp;

/// <summary>
/// 端点响应的序列化上下文（AOT 友好，不用反射）
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BannerView))]
[JsonSerializable(typeof(ConfigView))]
[JsonSerializable(typeof(LeaderView))]
internal sealed partial class SampleJsonContext : JsonSerializerContext;
