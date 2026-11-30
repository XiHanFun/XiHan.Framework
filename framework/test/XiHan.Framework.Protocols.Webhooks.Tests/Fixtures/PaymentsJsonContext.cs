// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 支付请求与响应的源生成序列化上下文
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ConfirmPayment))]
[JsonSerializable(typeof(PaymentConfirmed))]
internal sealed partial class PaymentsJsonContext : JsonSerializerContext;
