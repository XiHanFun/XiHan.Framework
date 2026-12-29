// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Cli.Packaging;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Hosting.CommandLine.Runtime;

namespace XiHan.Framework.Cli.Commands;

/// <summary>
/// 把命令转发给应用自己的命令行宿主
/// </summary>
/// <remarks>
/// <c>dotnet run --project &lt;project&gt; --configuration &lt;c&gt; -- &lt;命令&gt; …</c>。项目取 <c>--project</c>，否则取当前目录 <c>xihan.app.json</c> 的 <c>project</c>，否则交给 <c>dotnet run</c> 自己找
/// </remarks>
internal sealed class ForwardCommand : ICommand
{
    /// <summary>
    /// 本工具自己消费、不转发的选项
    /// </summary>
    private static readonly string[] _ownOptions = ["project", "configuration"];

    /// <summary>
    /// 子进程启动器
    /// </summary>
    private readonly IProcessLauncher _launcher;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="name">命令名，原样作为应用命令行的命令</param>
    /// <param name="descriptionKey">命令说明的消息键</param>
    /// <param name="launcher">子进程启动器</param>
    public ForwardCommand(string name, string descriptionKey, IProcessLauncher launcher)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        DescriptionKey = descriptionKey ?? throw new ArgumentNullException(nameof(descriptionKey));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <inheritdoc />
    public string DescriptionKey { get; }

    /// <inheritdoc />
    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 拼出 dotnet run 的参数：先是本工具的选项，-- 之后是交给应用的命令行
        var arguments = new List<string> { "run" };
        var project = context.Option("project").TryGetValue(out var explicitProject) ? explicitProject : ProjectFromManifest();
        // 两处都没有指定项目：不带 --project，由 dotnet run 在当前目录找
        if (project is not null)
        {
            arguments.Add("--project");
            arguments.Add(project);
        }

        arguments.Add("--configuration");
        arguments.Add(context.Option("configuration").TryGetValue(out var configuration) ? configuration : "Release");
        // -- 之后的内容不再由 dotnet 解释，原样成为应用的参数
        arguments.Add("--");
        arguments.Add(Name);
        // 位置参数放在选项前面；有以 -- 开头的时候只能放到最后、用 -- 隔开，否则应用会把它当成选项
        var literal = context.Arguments.Any(LooksLikeOption);
        if (!literal)
        {
            arguments.AddRange(context.Arguments);
        }

        // 其余选项原样转发；标志在解析时已成 "true"，转发成 "--flag true" 语义相同
        foreach (var (option, values) in context.CommandLine.Options)
        {
            // 已经用在 dotnet run 上的选项不再转发给应用
            if (Array.IndexOf(_ownOptions, option) >= 0)
            {
                continue;
            }

            // 同一选项给了多次就按原顺序逐个转发
            foreach (var value in values)
            {
                // 值以 -- 开头时分成两个参数会被当成另一个选项：写成一个 --name=value
                if (LooksLikeOption(value))
                {
                    arguments.Add($"--{option}={value}");
                    continue;
                }

                arguments.Add("--" + option);
                arguments.Add(value);
            }
        }

        if (literal)
        {
            arguments.Add("--");
            arguments.AddRange(context.Arguments);
        }

        // 子进程能启动时把它的退出码原样返回；启动不了才写成失败
        var exit = await _launcher.RunAsync("dotnet", arguments, null, context.Output, context.Error, context.CancellationToken).ConfigureAwait(false);
        return exit.TryGetValue(out var code)
            ? code
            : await CommandLineFailure.WriteAsync(context.Error, exit.Error!, context.Services, null).ConfigureAwait(false);
    }

    /// <summary>
    /// 单独成一个参数时会不会被解析成选项或选项的结束符
    /// </summary>
    /// <param name="value">要转发的文本</param>
    /// <returns>以 <c>--</c> 开头为真</returns>
    private static bool LooksLikeOption(string value) => value.StartsWith("--", StringComparison.Ordinal);

    /// <summary>
    /// 当前目录有合法的应用清单时取它的项目
    /// </summary>
    /// <remarks>
    /// 没有或不合法时不猜
    /// </remarks>
    /// <returns>项目文件路径；没有清单或清单不合法时为 <see langword="null"/></returns>
    private static string? ProjectFromManifest()
    {
        var path = Path.Combine(Directory.GetCurrentDirectory(), AppManifestReader.DefaultFileName);
        // 当前目录没有应用清单：让 dotnet run 自己找项目
        if (!File.Exists(path))
        {
            return null;
        }

        return AppManifestReader.Read(path).TryGetValue(out var manifest) ? Path.Combine(Path.GetDirectoryName(path)!, manifest.Project) : null;
    }
}
