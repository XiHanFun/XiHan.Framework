// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Testing.Workspace.Tests.Fixtures;

/// <summary>
/// 规范向量 <c>primitives/error-codes.json</c> 的对象模型
/// </summary>
/// <param name="Valid">合文法的错误码</param>
/// <param name="Invalid">不合文法的错误码</param>
internal sealed record ErrorCodeVectors(string[] Valid, string[] Invalid);
