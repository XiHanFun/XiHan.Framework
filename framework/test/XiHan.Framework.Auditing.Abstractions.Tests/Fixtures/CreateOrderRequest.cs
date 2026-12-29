// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Auditing.Abstractions.Tests.Fixtures;

/// <summary>
/// 创建请求
/// </summary>
/// <param name="Amount">金额</param>
internal sealed record CreateOrderRequest(decimal Amount);
