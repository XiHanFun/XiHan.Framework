// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using XiHan.Framework.Hosting.CommandLine.Runtime;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.CommandLine;

/// <summary>
/// 以命令行方式运行宿主：启动（装配并启动应用），执行一条命令，停止，返回退出码
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public static class CommandLineHostExtensions
{
    /// <summary>
    /// 启动宿主、执行 <paramref name="args"/> 对应的命令、停止宿主
    /// </summary>
    /// <remarks>
    /// Ctrl+C 取消当前命令（退出码 <see cref="CommandLineExitCodes.Cancelled"/>）
    /// </remarks>
    /// <param name="host">已构建、尚未启动的宿主</param>
    /// <param name="args">命令行参数，第一个非选项记号是命令名</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>进程退出码，0 为成功</returns>
    public static async Task<int> RunXiHanCommandLineAsync(this IHost host, IReadOnlyList<string> args, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(args);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Ctrl+C 先取消命令，让它按取消语义收尾，而不是直接终止进程
        void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        }

        Console.CancelKeyPress += OnCancelKeyPress;
        try
        {
            // 启动宿主时装配并启动应用，之后才执行命令
            await host.StartAsync(cancellation.Token).ConfigureAwait(false);
            try
            {
                return await host.Services.GetRequiredService<CommandLineRunner>().RunAsync(args, Console.Out, Console.Error, cancellation.Token).ConfigureAwait(false);
            }
            finally
            {
                // 停止不受命令取消影响：特性要按顺序正常关闭
                await host.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            // 事件挂在进程级的 Console 上，不摘掉会一直引用这次运行
            Console.CancelKeyPress -= OnCancelKeyPress;
        }
    }
}
