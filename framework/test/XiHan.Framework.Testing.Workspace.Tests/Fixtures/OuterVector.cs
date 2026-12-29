// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Testing.Workspace.Tests.Fixtures;

/// <summary>
/// 嵌着一个对象的向量模型
/// </summary>
/// <param name="Inner">嵌着的对象</param>
internal sealed record OuterVector(ConstructorVector Inner);
