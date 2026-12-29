// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Cli.Packaging;
using XiHan.Framework.Hosting.CommandLine;
using XiHan.Framework.Hosting.CommandLine.Commands;
using XiHan.Framework.Hosting.CommandLine.Runtime;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Commands;

/// <summary>
/// 命令 <c>pack</c>：从应用清单生成部署产物
/// </summary>
/// <remarks>
/// 用法：<c>pack [--manifest &lt;path&gt;] [--output &lt;dir&gt;] [--only dockerfile,kustomize,compose,aspire]</c>
/// 从应用清单生成部署产物，逐行输出写出的文件
/// </remarks>
internal sealed class PackCommand : ICommand
{
    /// <inheritdoc />
    public string Name => "pack";

    /// <inheritdoc />
    public string DescriptionKey => CliMessages.PackDescription;

    /// <inheritdoc />
    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 没给 --manifest 时用当前目录的 xihan.app.json
        var manifestPath = Path.GetFullPath(context.Option("manifest").TryGetValue(out var explicitManifest) ? explicitManifest : AppManifestReader.DefaultFileName);
        // 清单文件不存在
        if (!File.Exists(manifestPath))
        {
            return await CommandLineFailure.WriteAsync(context.Error, Error.NotFound(CliErrors.ManifestNotFound, CliMessages.ManifestNotFound, MessageArguments.Of(("path", manifestPath))), context.Services, null).ConfigureAwait(false);
        }

        // 读取并校验清单，不合法时把全部问题一次报出
        var read = AppManifestReader.Read(manifestPath);
        if (!read.TryGetValue(out var manifest))
        {
            return await CommandLineFailure.WriteAsync(context.Error, read.Error!, context.Services, null).ConfigureAwait(false);
        }

        // 缺省生成全部种类；给了 --only 时从空集起只加列出的
        var kinds = PackKinds.All;
        if (context.Option("only").TryGetValue(out var only))
        {
            kinds = PackKinds.None;
            foreach (var name in only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // 名字不认识，写的是数值（枚举解析也认），或是组合值 none / all：按用法错误退出
                if (!char.IsAsciiLetter(name[0]) || !Enum.TryParse<PackKinds>(name, ignoreCase: true, out var kind) || kind is PackKinds.None or PackKinds.All)
                {
                    return await CommandLineFailure.WriteAsync(context.Error, Error.Validation(CliErrors.ManifestInvalid, CliMessages.PackKindUnknown, MessageArguments.Of(("kind", name))), context.Services, null, CommandLineExitCodes.Usage).ConfigureAwait(false);
                }

                kinds |= kind;
            }
        }

        var manifestDirectory = Path.GetDirectoryName(manifestPath)!;
        // ConfigMap 不加密、读得到它的人多：进它的配置文件里有带值的凭据就不生成，也不写任何文件（ADR-0222）
        if (kinds.HasFlag(PackKinds.Kustomize))
        {
            foreach (var file in manifest.Config.Files)
            {
                var path = Path.Combine(manifestDirectory, file);
                // 列出的文件可以不存在（生成时写成空对象），只扫描存在的
                if (File.Exists(path) && ConfigSecretScanner.Scan(await File.ReadAllTextAsync(path, context.CancellationToken).ConfigureAwait(false)) is { Count: > 0 } keys)
                {
                    return await CommandLineFailure.WriteAsync(context.Error, Error.Validation(CliErrors.ConfigSecretEmbedded, CliMessages.PackConfigSecret, MessageArguments.Of(("file", file), ("keys", string.Join(", ", keys)))), context.Services, null).ConfigureAwait(false);
                }
            }
        }

        // 没给 --output 时输出到清单旁的 deploy 目录
        var outputDirectory = Path.GetFullPath(context.Option("output").TryGetValue(out var explicitOutput) ? explicitOutput : Path.Combine(manifestDirectory, "deploy"));
        // 先在内存里生成全部内容，再一起写盘
        var outputs = Packager.Generate(manifest, manifestDirectory, outputDirectory, kinds);
        await Packager.WriteAsync(outputs, outputDirectory, context.CancellationToken).ConfigureAwait(false);
        // 逐行列出写出的文件，最后给出汇总
        foreach (var output in outputs)
        {
            await context.Output.WriteLineAsync(output.Path.AsMemory(), context.CancellationToken).ConfigureAwait(false);
        }

        await context.Output.WriteLineAsync(CliMessages.PackWritten.L(("count", outputs.Count), ("output", outputDirectory)).AsMemory(), context.CancellationToken).ConfigureAwait(false);
        return CommandLineExitCodes.Success;
    }
}
