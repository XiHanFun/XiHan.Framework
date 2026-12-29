// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Scheduling.Kubernetes.Leases;

/// <summary>
/// Lease 与 Status 的序列化上下文：camelCase，空值不写出
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LeaseDocument))]
[JsonSerializable(typeof(StatusDocument))]
internal sealed partial class KubernetesJsonContext : JsonSerializerContext;
