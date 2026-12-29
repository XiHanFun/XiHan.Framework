// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel;
using System.Diagnostics;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli;

/// <summary>
/// 以 <see cref="Process"/> 启动子进程，标准输出与标准错误逐行转发到写入器
/// </summary>
/// <remarks>
/// 取消时结束子进程
/// </remarks>
internal sealed class ProcessLauncher : IProcessLauncher
{
    /// <inheritdoc />
    public async ValueTask<Result<int>> RunAsync(string fileName, IReadOnlyList<string> arguments, string? workingDirectory, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        // 不经 shell 启动，两路输出都重定向过来
        var start = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = workingDirectory ?? string.Empty,
        };
        // 参数逐个加入，由运行时负责转义，含空格的参数不会被拆开
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };
        try
        {
            // 没有启动出新的进程
            if (!process.Start())
            {
                return Error.Unavailable(CliErrors.DotnetUnavailable, CliMessages.DotnetUnavailable, MessageArguments.Of(("reason", fileName)));
            }
        }
        catch (Win32Exception exception)
        {
            // 找不到可执行文件，或没有权限执行
            return Error.Unavailable(CliErrors.DotnetUnavailable, CliMessages.DotnetUnavailable, MessageArguments.Of(("reason", exception.Message)));
        }

        // 两路输出并行转发，避免某一路缓冲区满把子进程卡住
        var pumpOutput = PumpAsync(process.StandardOutput, output, cancellationToken);
        var pumpError = PumpAsync(process.StandardError, error, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消：连同子进程派生的进程一起结束，再把取消继续抛给调用方
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // 已经退出
            }

            throw;
        }

        // 进程退出后还要等两路输出转发完，不丢掉末尾的几行
        await Task.WhenAll(pumpOutput, pumpError).ConfigureAwait(false);
        return Result.Success(process.ExitCode);
    }

    /// <summary>
    /// 逐行把一路输出转发到写入器
    /// </summary>
    /// <param name="reader">子进程的一路输出</param>
    /// <param name="writer">转发到的写入器</param>
    /// <param name="cancellationToken">取消令牌</param>
    private static async Task PumpAsync(StreamReader reader, TextWriter writer, CancellationToken cancellationToken)
    {
        // 读到结尾说明子进程已关闭这一路输出
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }
}
