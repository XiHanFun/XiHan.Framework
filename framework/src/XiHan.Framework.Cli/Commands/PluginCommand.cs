// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Cli.Plugins;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Hosting.CommandLine.Runtime;
using XiHan.Framework.Plugins.OutOfProcess;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Cli.Commands;

/// <summary>
/// 命令 <c>plugin verify</c>：以宿主身份核对一个进程外插件
/// </summary>
/// <remarks>
/// 用法：<c>plugin verify --dir &lt;插件目录&gt; [--timeout &lt;秒&gt;] [--config &lt;json&gt;] [--sample &lt;操作&gt;=&lt;json&gt;]… [--exclude &lt;操作&gt;]… [--envelopes &lt;操作&gt;] [--case &lt;用例&gt;]… [--json] [--quiet]</c>。
/// 插件可以用任何语言写；核对逻辑与一致性套件 <c>PluginProtocolConformance</c> 是同一份源码（ADR-0403）。
/// 有用例没过时退出码为 1：结论在标准输出里，不是命令出错，标准错误不写失败 JSON
/// </remarks>
internal sealed class PluginCommand : ICommand
{
    /// <summary>
    /// 唯一的子命令
    /// </summary>
    private const string VerifyVerb = "verify";

    /// <inheritdoc />
    public string Name => "plugin";

    /// <inheritdoc />
    public string DescriptionKey => CliMessages.PluginDescription;

    /// <inheritdoc />
    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var verb = context.Arguments.Count > 0 ? context.Arguments[0] : string.Empty;
        // 子命令没写或不认识
        if (!string.Equals(verb, VerifyVerb, StringComparison.Ordinal))
        {
            return await CommandLineFailure.WriteAsync(context.Error, Error.Validation(CommandLineErrors.UsageInvalid, CliMessages.PluginVerbUnknown, MessageArguments.Of(("verb", verb))), context.Services, null, CommandLineExitCodes.Usage).ConfigureAwait(false);
        }

        var parsed = PluginVerifyArgumentsParser.Parse(context.CommandLine);
        // 选项不对：用法错误
        if (!parsed.TryGetValue(out var arguments))
        {
            return await CommandLineFailure.WriteAsync(context.Error, parsed.Error!, context.Services, null, CommandLineExitCodes.Usage).ConfigureAwait(false);
        }

        // 目录里不是能启动的进程外插件：每个用例都会以同一个原因失败，先报出来
        if (FindDirectoryProblem(arguments.Options.PluginDirectory) is { } problem)
        {
            return await CommandLineFailure.WriteAsync(context.Error, problem, context.Services, null).ConfigureAwait(false);
        }

        var json = context.HasOption("json");
        IReadOnlyList<PluginCaseResult> results;
        // 转发到用例跑完为止，之后迟到的输出不再写
        using (var output = new PluginOutputLogger(context.Error))
        {
            ILogger logger = context.HasOption("quiet") ? NullLogger.Instance : output;
            results = await PluginVerificationRunner.RunAsync(
                arguments with { Options = arguments.Options with { Logger = logger } },
                result => json ? Task.CompletedTask : WriteResultAsync(context, result),
                context.CancellationToken).ConfigureAwait(false);
        }

        // JSON 等全部跑完一次写出，文本已经逐条写过，只差汇总
        if (json)
        {
            await context.Output.WriteLineAsync(JsonSerializer.Serialize(results, PluginVerificationJsonContext.Default.IReadOnlyListPluginCaseResult).AsMemory(), context.CancellationToken).ConfigureAwait(false);
        }
        else
        {
            await WriteSummaryAsync(context, results).ConfigureAwait(false);
        }

        return results.All(static result => result.Passed) ? CommandLineExitCodes.Success : CommandLineExitCodes.Unexpected;
    }

    /// <summary>
    /// 目录里是否有能启动的进程外插件
    /// </summary>
    /// <param name="directory">插件目录的绝对路径</param>
    /// <returns>清单读不出、不是进程外插件、没写入口或入口文件不存在的错误；都没有问题为 <see langword="null"/></returns>
    private static Error? FindDirectoryProblem(string directory)
    {
        var read = PluginManifests.Read(directory, PluginIsolation.OutOfProcess);
        // 清单读不出，或描述的不是进程外插件
        if (!read.TryGetValue(out var manifest))
        {
            return read.Error;
        }

        // 清单没写入口：没有东西可启动
        if (string.IsNullOrWhiteSpace(manifest.Entry))
        {
            return Error.Validation(PluginErrors.InvalidSource, PluginMessages.EntryRequired, MessageArguments.Of(("id", manifest.Id)));
        }

        return OutOfProcessPluginHost.ResolveExecutable(directory, manifest.Entry) is null ? PluginPreflight.EntryMissing(Path.Combine(directory, manifest.Entry)) : null;
    }

    /// <summary>
    /// 写一行用例结果
    /// </summary>
    /// <remarks>
    /// <c>PASS</c> 后面是用时，<c>SKIP</c> 与 <c>FAIL</c> 后面是原因；三个标记与用例名是给脚本认的，不翻译
    /// </remarks>
    /// <param name="context">命令环境</param>
    /// <param name="result">用例的结果</param>
    private static Task WriteResultAsync(CommandContext context, PluginCaseResult result)
    {
        var (mark, note) = result switch
        {
            { Skipped: true } => ("SKIP", result.Message),
            { Passed: true } => ("PASS", result.DurationMs.ToString(CultureInfo.InvariantCulture) + " ms"),
            _ => ("FAIL", result.Message),
        };
        return context.Output.WriteLineAsync($"{mark}  {result.Case,-20}  {note}".AsMemory(), context.CancellationToken);
    }

    /// <summary>
    /// 空一行后写汇总
    /// </summary>
    /// <param name="context">命令环境</param>
    /// <param name="results">各用例的结果</param>
    private static async Task WriteSummaryAsync(CommandContext context, IReadOnlyList<PluginCaseResult> results)
    {
        var skipped = results.Count(static result => result.Skipped);
        var failed = results.Count(static result => !result.Passed);
        await context.Output.WriteLineAsync().ConfigureAwait(false);
        await context.Output.WriteLineAsync(CliMessages.PluginSummary.L(("passed", results.Count - skipped - failed), ("failed", failed), ("skipped", skipped)).AsMemory(), context.CancellationToken).ConfigureAwait(false);
    }
}
