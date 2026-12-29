// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 载荷路径向量里的订单请求：<c>{ lines: [ { quantity } ] }</c>
/// </summary>
/// <param name="Lines">明细</param>
internal sealed record VectorOrder(List<VectorLine> Lines);
