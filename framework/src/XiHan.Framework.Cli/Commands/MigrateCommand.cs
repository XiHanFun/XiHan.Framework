// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text;
using System.Text.Json;
using XiHan.Framework.Cli.Migration;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Hosting.CommandLine.Runtime;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Commands;

/// <summary>
/// 命令 <c>migrate</c>：按来源版本的规则集改写应用代码
/// </summary>
/// <remarks>
/// 用法：<c>migrate &lt;来源版本&gt; [--path &lt;目录|.csproj|.slnx&gt;] [--fixers &lt;规则编号,…&gt;] [--dry-run] [--report &lt;文件&gt;]</c>
/// 按来源版本的规则集（<c>spec/migration/README.md</c>）改写应用代码，打印每条规则的改动与标记
/// </remarks>
/// <param name="ruleSets">工具认识的规则集；运行时是 <see cref="MigrationRuleSets.All"/>，测试可以换成自己的</param>
internal sealed class MigrateCommand(IReadOnlyList<MigrationRuleSet> ruleSets) : ICommand
{
    /// <inheritdoc />
    public string Name => "migrate";

    /// <inheritdoc />
    public string DescriptionKey => CliMessages.MigrateDescription;

    /// <inheritdoc />
    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var version = context.Arguments.Count > 0 ? context.Arguments[0] : string.Empty;
        // 第一个位置参数是来源版本，按它选规则集
        var ruleSet = ruleSets.FirstOrDefault(set => string.Equals(set.Version, version, StringComparison.OrdinalIgnoreCase));
        if (ruleSet is null)
        {
            // 同一个错误码，文案区分「有规则集但版本不对」与「这一版工具没有任何规则集」
            var error = ruleSets.Count == 0
                ? Error.Validation(CliErrors.MigrateVersionUnknown, CliMessages.MigrateNoRuleSets, MessageArguments.Of(("version", version)))
                : Error.Validation(CliErrors.MigrateVersionUnknown, CliMessages.MigrateVersionUnknown, MessageArguments.Of(("version", version), ("known", string.Join(", ", ruleSets.Select(static set => set.Version)))));
            return await CommandLineFailure.WriteAsync(context.Error, error, context.Services, null, CommandLineExitCodes.Usage).ConfigureAwait(false);
        }

        var path = Path.GetFullPath(context.Option("path").TryGetValue(out var explicitPath) ? explicitPath : ".");
        // 要迁移的路径既不是目录也不是文件
        if (!Directory.Exists(path) && !File.Exists(path))
        {
            return await CommandLineFailure.WriteAsync(context.Error, Error.NotFound(CliErrors.MigratePathNotFound, CliMessages.MigratePathNotFound, MessageArguments.Of(("path", path))), context.Services, null).ConfigureAwait(false);
        }

        // 缺省执行规则集的全部规则；给了 --fixers 时只执行选中的
        var fixers = ruleSet.Fixers;
        if (context.Option("fixers").TryGetValue(out var selection))
        {
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 逐个核对规则编号，有一个不认识就按用法错误退出，不动任何文件
            foreach (var id in selection.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!ruleSet.Ids.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    return await CommandLineFailure.WriteAsync(context.Error, Error.Validation(CliErrors.MigrateFixerUnknown, CliMessages.MigrateFixerUnknown, MessageArguments.Of(("fixer", id), ("known", string.Join(", ", ruleSet.Ids)))), context.Services, null, CommandLineExitCodes.Usage).ConfigureAwait(false);
                }

                selected.Add(id);
            }

            // 子集仍按规则集的顺序执行
            fixers = ruleSet.Fixers.Where(fixer => selected.Contains(fixer.Id)).ToList();
        }

        // 执行迁移；试运行时只统计，不写盘
        var dryRun = context.HasOption("dry-run");
        var report = new MigrationRunner(path, ruleSet.Version, fixers, dryRun).Run(context.CancellationToken);
        await WriteTableAsync(context, report).ConfigureAwait(false);
        // 给了 --report 时另写一份 JSON 报告，试运行也写
        if (context.Option("report").TryGetValue(out var reportPath))
        {
            var fullPath = Path.GetFullPath(reportPath);
            await File.WriteAllTextAsync(fullPath, JsonSerializer.Serialize(report, MigrationJsonContext.Default.MigrationReport), new UTF8Encoding(false), context.CancellationToken).ConfigureAwait(false);
            await context.Output.WriteLineAsync(CliMessages.MigrateReportWritten.L(("path", fullPath)).AsMemory(), context.CancellationToken).ConfigureAwait(false);
        }

        // 试运行：提醒用户文件都没有改
        if (dryRun)
        {
            await context.Output.WriteLineAsync(CliMessages.MigrateDryRun.L().AsMemory(), context.CancellationToken).ConfigureAwait(false);
        }

        return CommandLineExitCodes.Success;
    }

    /// <summary>
    /// 终端表格：每条规则一行，再列全部标记，最后一行汇总
    /// </summary>
    /// <param name="context">命令环境</param>
    /// <param name="report">本次迁移的报告</param>
    private static async Task WriteTableAsync(CommandContext context, MigrationReport report)
    {
        // 表头文案用 | 分隔各列的列名
        var headers = CliMessages.MigrateTableHeader.L().Split('|');
        // 列宽取表头的长度，且不小于 8
        var widths = headers.Select(static header => Math.Max(header.Length, 8)).ToArray();
        var builder = new StringBuilder();
        builder.Append(headers[0].PadRight(widths[0]));
        for (var index = 1; index < headers.Length; index++)
        {
            builder.Append("  ").Append(headers[index].PadLeft(widths[index]));
        }

        await context.Output.WriteLineAsync(builder.ToString().AsMemory(), context.CancellationToken).ConfigureAwait(false);
        // 每条规则一行：改动数、标记数、涉及的文件数，数字右对齐
        foreach (var rule in report.Rules)
        {
            builder.Clear();
            builder.Append(rule.Id.PadRight(widths[0]));
            builder.Append("  ").Append(rule.Changed.ToString(CultureInfo.InvariantCulture).PadLeft(widths[1]));
            builder.Append("  ").Append(rule.Markers.ToString(CultureInfo.InvariantCulture).PadLeft(widths[2]));
            builder.Append("  ").Append(rule.Files.Count.ToString(CultureInfo.InvariantCulture).PadLeft(widths[3]));
            await context.Output.WriteLineAsync(builder.ToString().AsMemory(), context.CancellationToken).ConfigureAwait(false);
        }

        // 有留给人处理的标记：空一行后逐条给出文件与行号
        if (report.Markers.Count > 0)
        {
            await context.Output.WriteLineAsync().ConfigureAwait(false);
            foreach (var marker in report.Markers)
            {
                await context.Output.WriteLineAsync($"{marker.File}:{marker.Line.ToString(CultureInfo.InvariantCulture)}  {marker.Rule}  {marker.Message}".AsMemory(), context.CancellationToken).ConfigureAwait(false);
            }
        }

        // 同一个文件可能被多条规则改到，汇总时去重
        var files = report.Rules.SelectMany(static rule => rule.Files).Distinct(StringComparer.Ordinal).Count();
        await context.Output.WriteLineAsync().ConfigureAwait(false);
        await context.Output.WriteLineAsync(CliMessages.MigrateSummary.L(("files", files), ("changed", report.Rules.Sum(static rule => rule.Changed)), ("markers", report.Markers.Count)).AsMemory(), context.CancellationToken).ConfigureAwait(false);
    }
}
