// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Serialization;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 订单请求与响应的源生成序列化上下文
/// </summary>
/// <remarks>
/// camelCase 属性名，允许从字符串读数字（路由值与查询串都是字符串）
/// </remarks>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(OrderRequest))]
[JsonSerializable(typeof(OrderReportRequest))]
[JsonSerializable(typeof(OrderFilterRequest))]
[JsonSerializable(typeof(OrderMeasureRequest))]
[JsonSerializable(typeof(OrderSearchRequest))]
[JsonSerializable(typeof(OrderReply))]
[JsonSerializable(typeof(FlakyReply))]
internal sealed partial class OrdersJsonContext : JsonSerializerContext;
