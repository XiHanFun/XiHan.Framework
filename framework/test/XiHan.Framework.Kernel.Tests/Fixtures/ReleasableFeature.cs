// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Tests.Fixtures;

/// <summary>
/// 记录生命周期与释放的特性，同步与异步释放都实现
/// </summary>
/// <param name="manifest">特性清单</param>
/// <param name="log">事件日志，每个事件写一行 <c>configure:</c>、<c>start:</c>、<c>stop:</c>、<c>dispose:</c> 或 <c>dispose-async:</c> 加清单 ID</param>
internal sealed class ReleasableFeature(Manifest manifest, List<string> log) : IHostedFeature, IDisposable, IAsyncDisposable
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = manifest;

    /// <summary>
    /// 配置时在记录事件之后执行的行为
    /// </summary>
    public Action<FeatureContext>? OnConfigure { get; init; }

    /// <summary>
    /// 启动时在记录事件之后执行的行为
    /// </summary>
    public Action? OnStart { get; init; }

    /// <summary>
    /// 释放时在记录事件之后执行的行为
    /// </summary>
    /// <remarks>
    /// 用于注入释放失败
    /// </remarks>
    public Action? OnRelease { get; init; }

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        log.Add($"configure:{Manifest.Id}");
        OnConfigure?.Invoke(context);
    }

    /// <inheritdoc />
    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        log.Add($"start:{Manifest.Id}");
        OnStart?.Invoke();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        log.Add($"stop:{Manifest.Id}");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        log.Add($"dispose:{Manifest.Id}");
        OnRelease?.Invoke();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 先让出线程，再记事件：只等同步部分的调用方会漏掉它
        await Task.Yield();
        log.Add($"dispose-async:{Manifest.Id}");
        OnRelease?.Invoke();
    }
}
