// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using XiHan.Framework.Plugins.Conformance.Verification;

namespace XiHan.Framework.Cli.Plugins;

/// <summary>
/// 依次执行用例并收集结果
/// </summary>
internal static class PluginVerificationRunner
{
    /// <summary>
    /// 执行
    /// </summary>
    /// <remarks>
    /// 每个用例用一个新的核对器，单独起一个插件进程；一个没过不影响后面的
    /// </remarks>
    /// <param name="arguments">核对的输入与要跑的用例</param>
    /// <param name="completed">每跑完一个用例调用一次，用于边跑边输出</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>各用例的结果，按执行顺序</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> 已取消；进行中的插件进程先终止</exception>
    public static async Task<IReadOnlyList<PluginCaseResult>> RunAsync(PluginVerifyArguments arguments, Func<PluginCaseResult, Task> completed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(completed);
        var results = new List<PluginCaseResult>(arguments.Cases.Count);
        foreach (var verificationCase in arguments.Cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await RunAsync(verificationCase, arguments.Options, cancellationToken).ConfigureAwait(false);
            results.Add(result);
            await completed(result).ConfigureAwait(false);
        }

        return results;
    }

    /// <summary>
    /// 执行一个用例
    /// </summary>
    /// <param name="verificationCase">要执行的用例</param>
    /// <param name="options">核对的输入</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>这个用例的结果</returns>
    private static async Task<PluginCaseResult> RunAsync(PluginVerificationCase verificationCase, PluginVerificationOptions options, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var skipped = false;
        string? message = null;
        try
        {
            await verificationCase.Run(new PluginVerifier(options, cancellationToken)).ConfigureAwait(false);
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // 取消会让进行中的调用以各种异常结束：一律按取消处理，不记成插件没过
            throw new OperationCanceledException(cancellationToken);
        }
        catch (PluginCheckSkippedException exception)
        {
            // 不适用于这个插件
            skipped = true;
            message = exception.Message;
        }
        catch (PluginCheckException exception)
        {
            // 行为与协议不符
            message = exception.Message;
        }
        catch (Exception exception)
        {
            // 插件没有按协议应答（如连接断开、以 gRPC 状态结束）：同样是没过，带上异常的类型便于判断
            message = $"{exception.GetType().Name}: {exception.Message}";
        }

        return new PluginCaseResult(verificationCase.Name, skipped || message is null, skipped, message, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
}
