// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace SimpleCli;

/// <summary>
/// 问候请求
/// </summary>
/// <param name="Name">被问候者</param>
/// <param name="Times">重复次数</param>
public sealed record GreetRequest(string Name, int Times = 1);
