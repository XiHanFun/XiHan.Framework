// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.AI.Abstractions.Tests.Fixtures;

/// <summary>
/// 回显请求
/// </summary>
internal sealed record EchoRequest(string? Text, int Repeat = 1);
