// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Cli.Commands;
using XiHan.Framework.Cli.Migration;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Hosting.CommandLine.Parsing;
using XiHan.Framework.Hosting.CommandLine.Runtime;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Localization.InMemory;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli;

/// <summary>
/// 组装工具的服务与命令并执行一条命令行
/// </summary>
/// <remarks>
/// 工具不是 XiHan 应用：没有能力图谱与管道，只借用命令行宿主的解析、帮助、失败输出与退出码
/// </remarks>
internal static class CliHost
{
    /// <summary>
    /// 执行
    /// </summary>
    /// <param name="args">命令行参数，第一个非选项记号是命令名</param>
    /// <param name="output">标准输出的写入器</param>
    /// <param name="error">标准错误的写入器</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>进程退出码，0 为成功</returns>
    public static ValueTask<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, CancellationToken cancellationToken)
        => RunAsync(args, output, error, new ProcessLauncher(), cancellationToken);

    /// <summary>
    /// 以指定的子进程启动器执行（测试用）
    /// </summary>
    /// <param name="args">命令行参数，第一个非选项记号是命令名</param>
    /// <param name="output">标准输出的写入器</param>
    /// <param name="error">标准错误的写入器</param>
    /// <param name="launcher">子进程启动器，转发命令经它运行应用</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>进程退出码，0 为成功</returns>
    public static ValueTask<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, IProcessLauncher launcher, CancellationToken cancellationToken)
        => RunAsync(args, output, error, launcher, MigrationRuleSets.All, cancellationToken);

    /// <summary>
    /// 以指定的子进程启动器与迁移规则集执行（测试用）
    /// </summary>
    /// <param name="args">命令行参数，第一个非选项记号是命令名</param>
    /// <param name="output">标准输出的写入器</param>
    /// <param name="error">标准错误的写入器</param>
    /// <param name="launcher">子进程启动器，转发命令经它运行应用</param>
    /// <param name="migrationRuleSets"><c>migrate</c> 可用的规则集</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>进程退出码，0 为成功</returns>
    public static ValueTask<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, IProcessLauncher launcher, IReadOnlyList<MigrationRuleSet> migrationRuleSets, CancellationToken cancellationToken)
        => RunAsync(args, output, error, launcher, migrationRuleSets, null, cancellationToken);

    /// <summary>
    /// 以指定的子进程启动器、迁移规则集与 <c>mcp</c> 的输入执行（测试用）
    /// </summary>
    /// <remarks>
    /// <paramref name="input"/> 为空时 <c>mcp</c> 读标准输入的字节
    /// </remarks>
    /// <param name="args">命令行参数，第一个非选项记号是命令名</param>
    /// <param name="output">标准输出的写入器</param>
    /// <param name="error">标准错误的写入器</param>
    /// <param name="launcher">子进程启动器，转发命令经它运行应用</param>
    /// <param name="migrationRuleSets"><c>migrate</c> 可用的规则集</param>
    /// <param name="input"><c>mcp</c> 的输入流；为 <see langword="null"/> 时读标准输入</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>进程退出码，0 为成功</returns>
    public static async ValueTask<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter error, IProcessLauncher launcher, IReadOnlyList<MigrationRuleSet> migrationRuleSets, Stream? input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(migrationRuleSets);
        var services = new ServiceCollection();
        // 文案按 --locale 或当前 UI 文化协商；工具自己的目录加上命令行宿主、插件协议与内核的目录，失败文案才能翻译
        var localization = new LocalizationOptions();
        var requested = CommandLineParser.Parse(args).Option("locale").TryGetValue(out var locale) ? locale : CultureInfo.CurrentUICulture.Name;
        localization = localization with { DefaultLocale = localization.Negotiate([requested]) };
        var localizer = new InMemoryMessageLocalizer(
            [CliMessages.Catalog, CommandLineMessages.Catalog, PluginMessages.Catalog, MessageCatalog.FromEmbeddedResources("primitives", typeof(Error)), MessageCatalog.FromEmbeddedResources("kernel", typeof(Kernel.Hosting.App))],
            localization);
        // 同一个本地化器以两个接口登记：一个翻译失败，一个供消息键直接取文案
        services.AddSingleton<IMessageLocalizer>(localizer);
        services.AddSingleton<IMessageResolver>(localizer);
        services.AddSingleton(launcher);
        // 工具自己实现的命令逐个显式登记
        services.AddXiHanCommand<HelpCommand>();
        services.AddXiHanCommand<VersionCommand>();
        services.AddXiHanCommand<PackCommand>();
        services.AddSingleton<ICommand>(new MigrateCommand(migrationRuleSets));
        services.AddSingleton<ICommand>(new McpCommand(input));
        services.AddXiHanCommand<SetupCommand>();
        services.AddXiHanCommand<PluginCommand>();
        // 这四个命令要看应用自己装配出的结果，转发给应用的命令行宿主执行
        foreach (var (name, description) in new[] { ("graph", CliMessages.GraphDescription), ("pipeline", CliMessages.PipelineDescription), ("operations", CliMessages.OperationsDescription), ("invoke", CliMessages.InvokeDescription) })
        {
            services.AddSingleton<ICommand>(provider => new ForwardCommand(name, description, provider.GetRequiredService<IProcessLauncher>()));
        }

        services.AddSingleton(static provider => new CommandLineRunner(provider, provider.GetServices<ICommand>()));
        await using var provider = services.BuildServiceProvider();
        // 消息键直接取文案时也用上面协商出的区域
        MessageScope.SetDefault(localizer, localization.DefaultLocale);
        return await provider.GetRequiredService<CommandLineRunner>().RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
    }
}
