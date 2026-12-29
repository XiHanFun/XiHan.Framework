// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Tests;

/// <summary>
/// 替换进程标准输出与标准错误的用例
/// </summary>
/// <remarks>
/// <see cref="Console.SetOut"/> 与 <see cref="Console.SetError"/> 是进程级的：替换期间并行用例的控制台输出也会写进来，执行命令又会设置进程级的默认消息作用域。这个集合不与其他集合并行
/// </remarks>
[CollectionDefinition(nameof(ProcessConsoleGroup), DisableParallelization = true)]
public sealed class ProcessConsoleGroup;
