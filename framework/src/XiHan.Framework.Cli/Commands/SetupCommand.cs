// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Cli.Integration;
using XiHan.Framework.Cli.Knowledge;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Hosting.CommandLine.Runtime;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Commands;

/// <summary>
/// 命令 <c>setup</c>：把知识库 MCP 服务写进编码助手的配置
/// </summary>
/// <remarks>
/// 用法：<c>setup --client &lt;claude|cursor|vscode|codex&gt; [--mode &lt;mcp|skill|both&gt;] [--pin &lt;版本&gt;] [--path &lt;目录&gt;] [--dry-run] [--check]</c>
/// 版本取 <c>--pin</c>，否则取项目引用的 <c>XiHan.Framework.*</c> 版本，再否则取本工具的版本；重复执行结果相同，JSON 配置只改本服务一项。
/// 要合并的配置读不了时以 <see cref="CliErrors.SetupConfigInvalid"/> 失败、一个文件都不写；<c>--dry-run</c> 不失败，在 stderr 写同一句说明，照样打印这一项的片段供手工合并
/// </remarks>
internal sealed class SetupCommand : ICommand
{
    /// <inheritdoc />
    public string Name => "setup";

    /// <inheritdoc />
    public string DescriptionKey => CliMessages.SetupDescription;

    /// <inheritdoc />
    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var client = context.Option("client").TryGetValue(out var explicitClient) ? explicitClient : string.Empty;
        // 没给 --client 或不在支持的列表里：按用法错误退出
        if (!SetupPlanner.Clients.Contains(client, StringComparer.Ordinal))
        {
            return await UsageAsync(context, Error.Validation(CliErrors.SetupOptionInvalid, CliMessages.SetupClientInvalid, MessageArguments.Of(("client", client), ("known", string.Join(", ", SetupPlanner.Clients))))).ConfigureAwait(false);
        }

        var mode = context.Option("mode").TryGetValue(out var explicitMode) ? explicitMode : "both";
        // --mode 不认识；没给时缺省为 both
        if (!SetupPlanner.Modes.Contains(mode, StringComparer.Ordinal))
        {
            return await UsageAsync(context, Error.Validation(CliErrors.SetupOptionInvalid, CliMessages.SetupModeInvalid, MessageArguments.Of(("mode", mode), ("known", string.Join(", ", SetupPlanner.Modes))))).ConfigureAwait(false);
        }

        var start = Path.GetFullPath(context.Option("path").TryGetValue(out var explicitPath) ? explicitPath : ".");
        var project = ProjectDetector.Detect(start);
        // 向上找不到 git 仓库或项目文件：不知道配置该写到哪里
        if (project.Root is null)
        {
            return await CommandLineFailure.WriteAsync(context.Error, Error.NotFound(CliErrors.SetupRootNotFound, CliMessages.SetupRootNotFound, MessageArguments.Of(("path", start))), context.Services, null).ConfigureAwait(false);
        }

        // 钉住的版本依次取 --pin、项目引用的框架版本、本工具自己的版本
        var version = context.Option("pin").TryGetValue(out var pin) ? pin : project.FrameworkVersion ?? FrameworkKnowledge.Version;
        // 这里只算出要做的事，还没有写盘
        var actions = SetupPlanner.Plan(client, mode, project.Root, version, OperatingSystem.IsWindows(), FrameworkKnowledge.ReadSkill());
        // 给了 --check：只核对是否已经生效，不写任何文件
        if (context.HasOption("check"))
        {
            return await CheckAsync(context, client, version, actions).ConfigureAwait(false);
        }

        // 先把要合并的 JSON 配置都读通再动手：任何一份读不了就一个文件都不写，不留下改了一半的项目；
        // 试运行本来就不写，读不了的记下来照样给出片段，失败文案让用户手工合并的就是这段
        var dryRun = context.HasOption("dry-run");
        var unreadable = new Dictionary<string, Error>(StringComparer.Ordinal);
        foreach (var action in actions.Where(static a => a.Kind == SetupActionKind.Json))
        {
            var read = SetupPlanner.ReadConfig(action.Path);
            // 这份配置能合并，接着看下一份
            if (read.IsSuccess)
            {
                continue;
            }

            // 真正执行时有一份读不了就停下，此时还没写过任何文件
            if (!dryRun)
            {
                return await CommandLineFailure.WriteAsync(context.Error, read.Error!, context.Services, null).ConfigureAwait(false);
            }

            unreadable[action.Path] = read.Error!;
        }

        // 按计划逐条执行并输出结果；试运行只输出
        foreach (var action in actions)
        {
            if (!dryRun)
            {
                var applied = SetupPlanner.Apply(action);
                // 写入失败：停在这里，前面已写入的动作不回滚
                if (!applied.IsSuccess)
                {
                    return await CommandLineFailure.WriteAsync(context.Error, applied.Error!, context.Services, null).ConfigureAwait(false);
                }
            }

            if (unreadable.TryGetValue(action.Path, out var problem))
            {
                // 提示不改变结果：stderr 写一行与真正执行时失败的 detail 相同的说明，stdout 改用手工添加的说法，退出码仍为 0
                await context.Error.WriteLineAsync(problem.Message.AsMemory(), context.CancellationToken).ConfigureAwait(false);
                await WriteAsync(context, CliMessages.SetupPrint.L(("path", action.Path))).ConfigureAwait(false);
            }
            else
            {
                await WriteAsync(context, Describe(action, dryRun)).ConfigureAwait(false);
            }
            // JSON 配置与只打印的动作附上片段；技能文件不打印全文
            if (action.Kind != SetupActionKind.File)
            {
                await WriteAsync(context, SetupPlanner.Snippet(action)).ConfigureAwait(false);
            }
        }

        return CommandLineExitCodes.Success;
    }

    /// <summary>
    /// 一条动作的说明
    /// </summary>
    /// <param name="action">要说明的动作</param>
    /// <param name="dryRun">是否为试运行；为真时说明的是计划而不是结果</param>
    /// <returns>按当前区域翻译的一行说明</returns>
    private static string Describe(SetupAction action, bool dryRun) => action.Kind switch
    {
        // 合并进 JSON 配置：说明改了哪个文件的哪张服务表
        SetupActionKind.Json => (dryRun ? CliMessages.SetupJsonPlanned : CliMessages.SetupJsonWritten).L(("server", KnowledgeFeature.ServerName), ("key", action.Key), ("path", action.Path)),
        SetupActionKind.File => (dryRun ? CliMessages.SetupFilePlanned : CliMessages.SetupFileWritten).L(("path", action.Path)),
        // 只打印的动作：提示用户把片段放进哪个配置文件
        _ => CliMessages.SetupPrint.L(("path", action.Path)),
    };

    /// <summary>
    /// 核对全部动作是否已生效
    /// </summary>
    /// <remarks>
    /// 都已生效时成功，否则以 <see cref="CliErrors.SetupNotReady"/> 列出未生效的项
    /// </remarks>
    /// <param name="context">命令环境</param>
    /// <param name="client">编码助手的名字</param>
    /// <param name="version">应当钉住的工具版本</param>
    /// <param name="actions">要核对的动作</param>
    /// <returns>进程退出码，全部生效时为 0</returns>
    private static async Task<int> CheckAsync(CommandContext context, string client, string version, IReadOnlyList<SetupAction> actions)
    {
        var problems = actions.Select(SetupPlanner.Check).OfType<string>().ToList();
        // 有未生效的项：以冲突失败退出，脚本可以据退出码判断
        if (problems.Count > 0)
        {
            var error = Error.Conflict(CliErrors.SetupNotReady, CliMessages.SetupNotReady, MessageArguments.Of(("client", client), ("problems", string.Join("; ", problems))));
            return await CommandLineFailure.WriteAsync(context.Error, error, context.Services, null).ConfigureAwait(false);
        }

        await WriteAsync(context, CliMessages.SetupReady.L(("client", client), ("version", version))).ConfigureAwait(false);
        return CommandLineExitCodes.Success;
    }

    /// <summary>
    /// 用法错误：按 64 退出
    /// </summary>
    /// <param name="context">命令环境</param>
    /// <param name="error">要写出的失败</param>
    /// <returns>用法错误的退出码</returns>
    private static Task<int> UsageAsync(CommandContext context, Error error)
        => CommandLineFailure.WriteAsync(context.Error, error, context.Services, null, CommandLineExitCodes.Usage);

    /// <summary>
    /// 写一行到标准输出
    /// </summary>
    /// <param name="context">命令环境</param>
    /// <param name="text">已翻译的文本</param>
    private static Task WriteAsync(CommandContext context, string text)
        => context.Output.WriteLineAsync(text.AsMemory(), context.CancellationToken);
}
