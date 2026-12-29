// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.AI.Abstractions.Tests.Fixtures;

/// <summary>
/// 回显响应：文本与执行它的调用的追踪 ID
/// </summary>
internal sealed record EchoResponse(string Echo, string TraceId, string? Tenant);
