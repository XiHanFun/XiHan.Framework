// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;

namespace XiHan.Framework.Hosting.CommandLine.Commands;

/// <summary>
/// <c>pipeline</c>：打印管道的阶段与中间件（<see cref="App.DescribePipeline"/>）
/// </summary>
internal sealed class PipelineCommand : ICommand
{
    /// <inheritdoc />
    public string Name => "pipeline";

    /// <inheritdoc />
    public string DescriptionKey => CommandLineMessages.PipelineDescription;

    /// <inheritdoc />
    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        await context.Output.WriteLineAsync(context.Services.GetRequiredService<App>().DescribePipeline()).ConfigureAwait(false);
        return CommandLineExitCodes.Success;
    }
}
