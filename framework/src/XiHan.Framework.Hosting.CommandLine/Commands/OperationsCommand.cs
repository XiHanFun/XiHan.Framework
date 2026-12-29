// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Operations;

namespace XiHan.Framework.Hosting.CommandLine.Commands;

/// <summary>
/// <c>operations</c>
/// </summary>
/// <remarks>
/// 按行列出登记表里的操作：ID、稳定性、暴露的协议、权限或策略，制表符分隔
/// </remarks>
internal sealed class OperationsCommand : ICommand
{
    /// <inheritdoc />
    public string Name => "operations";

    /// <inheritdoc />
    public string DescriptionKey => CommandLineMessages.OperationsDescription;

    /// <inheritdoc />
    public async ValueTask<int> ExecuteAsync(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 每个操作一行，列以制表符分隔：ID、稳定性、暴露范围、授权要求
        foreach (var descriptor in context.Services.GetRequiredService<OperationRegistry>().All())
        {
            var contract = descriptor.Contract;
            var authorization = contract.Permission is { } permission ? "permission=" + permission : contract.Policy is { } policy ? "policy=" + policy : null;
            // 二次验证与权限同列，逗号分隔：列数不变，没有要求的操作输出与以前相同
            if (contract.StepUpMaxAge is { } maxAge)
            {
                authorization = (authorization is null ? string.Empty : authorization + ",") + "stepUpMaxAge=" + maxAge.ToString(CultureInfo.InvariantCulture);
            }

            await context.Output.WriteLineAsync($"{descriptor.Id}\t{contract.Stability}\t{contract.Expose}\t{authorization ?? "-"}").ConfigureAwait(false);
        }

        return CommandLineExitCodes.Success;
    }
}
