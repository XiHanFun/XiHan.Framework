// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Hosting;

namespace XiHan.Framework.Hosting.AspNetCore.Tests;

/// <summary>
/// 启动时往写入器写一行标记的宿主服务
/// </summary>
/// <remarks>
/// 用来观察启动 Banner 相对其他宿主服务的先后
/// </remarks>
/// <param name="output">写入器</param>
/// <param name="marker">标记文本</param>
public sealed class MarkerHostedService(TextWriter output, string marker) : IHostedService
{
    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        output.WriteLine(marker);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
