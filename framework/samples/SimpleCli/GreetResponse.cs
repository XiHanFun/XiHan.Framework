// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace SimpleCli;

/// <summary>
/// 问候响应
/// </summary>
/// <param name="Message">问候语</param>
/// <param name="TraceId">本次调用的 trace-id</param>
public sealed record GreetResponse(string Message, string TraceId);
