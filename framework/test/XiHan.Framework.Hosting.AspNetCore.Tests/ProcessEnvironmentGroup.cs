// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Hosting.AspNetCore.Tests;

/// <summary>
/// 改进程环境变量的用例
/// </summary>
/// <remarks>
/// 环境变量是进程级的：设置期间同一程序集里并行构建的应用都会装载并监听同一个配置目录。这个集合不与其他集合并行
/// </remarks>
[CollectionDefinition(nameof(ProcessEnvironmentGroup), DisableParallelization = true)]
public sealed class ProcessEnvironmentGroup;
