// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 计时依赖 SqlSugar 进程级建表锁的用例
/// </summary>
/// <remarks>
/// SqlSugar 的建表与分表首写进同一把进程级的静态锁：并行的用例在别的库上建表时占着它（Oracle 一个用例要建全部的表），用例里的分表首写排在后面，计时随之失真。这个集合不与其他集合并行
/// </remarks>
[CollectionDefinition(nameof(CodeFirstLockGroup), DisableParallelization = true)]
public sealed class CodeFirstLockGroup;
