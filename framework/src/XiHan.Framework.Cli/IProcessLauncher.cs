// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli;

/// <summary>
/// 启动子进程并把它的输出接到给定的写入器
/// </summary>
/// <remarks>
/// 测试用假实现记录参数
/// </remarks>
internal interface IProcessLauncher
{
    /// <summary>
    /// 运行到结束，返回退出码
    /// </summary>
    /// <remarks>
    /// 无法启动时返回 <see cref="CliErrors.DotnetUnavailable"/>
    /// </remarks>
    /// <param name="fileName">可执行文件名或路径</param>
    /// <param name="arguments">命令行参数，每一项作为独立的参数传给子进程</param>
    /// <param name="workingDirectory">子进程的工作目录；为 <see langword="null"/> 时沿用当前目录</param>
    /// <param name="output">接收子进程标准输出的写入器</param>
    /// <param name="error">接收子进程标准错误的写入器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>子进程的退出码；子进程无法启动时为失败</returns>
    ValueTask<Result<int>> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, TextWriter output, TextWriter error, CancellationToken cancellationToken);
}
