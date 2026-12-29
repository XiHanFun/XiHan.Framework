// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 一次实体过滤器的暂停
/// </summary>
/// <param name="Filter">过滤器名</param>
/// <param name="Reason">暂停的原因</param>
/// <param name="Invocation">当前调用；管道外为无值</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record EntityFilterBypass(string Filter, string Reason, Maybe<InvocationContext> Invocation);
