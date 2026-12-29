// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

/// <summary>
/// 回显操作的响应：名字、调用方主体 ID 与认证方案
/// </summary>
internal sealed record PingResponse(string Name, string Principal, string? Scheme);
