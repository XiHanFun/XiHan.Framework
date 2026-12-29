// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Hosting.AspNetCore.Tests.Fixtures;

/// <summary>
/// 操作端点测试的请求
/// </summary>
/// <param name="Name">名字</param>
internal sealed record PingRequest(string? Name);
