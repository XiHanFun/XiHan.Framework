// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Security.Database.Tests.Fixtures;

/// <summary>
/// 写订单操作的请求：订单号
/// </summary>
/// <param name="Number">订单号</param>
internal sealed record OrderRequest(string Number);
