// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Filters;

/// <summary>
/// 实体过滤器解析条件时可用的上下文
/// </summary>
/// <remarks>
/// 作用域的服务与当前调用；管道外（后台循环、作业的存储轮询等）没有调用，由过滤器自己决定给出什么条件
/// </remarks>
/// <param name="Services">作用域的服务</param>
/// <param name="Invocation">当前调用；管道外为无值</param>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record EntityFilterContext(IServiceProvider Services, Maybe<InvocationContext> Invocation);
