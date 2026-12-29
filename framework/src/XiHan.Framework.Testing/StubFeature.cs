// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Testing;

/// <summary>
/// 记录生命周期事件、可注入行为的特性桩
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class StubFeature : IHostedFeature
{
    /// <summary>
    /// 按发生顺序记录的生命周期事件
    /// </summary>
    private readonly List<string> _events = [];

    /// <summary>
    /// 创建特性桩
    /// </summary>
    /// <param name="manifest">特性桩的清单</param>
    public StubFeature(Manifest manifest)
    {
        Manifest = manifest ?? throw new ArgumentNullException(nameof(manifest));
    }

    /// <inheritdoc />
    public Manifest Manifest { get; }

    /// <summary>
    /// 已记录的事件：<c>configure</c>、<c>start</c>、<c>stop</c>
    /// </summary>
    public IReadOnlyList<string> Events => _events;

    /// <summary>
    /// 配置时执行
    /// </summary>
    public Action<FeatureContext>? OnConfigure { get; init; }

    /// <summary>
    /// 启动时执行
    /// </summary>
    public Func<IServiceProvider, CancellationToken, Task>? OnStart { get; init; }

    /// <summary>
    /// 停止时执行
    /// </summary>
    public Func<CancellationToken, Task>? OnStop { get; init; }

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        _events.Add("configure");
        OnConfigure?.Invoke(context);
    }

    /// <inheritdoc />
    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // 先记事件再执行注入行为，行为抛出时事件也已留痕，便于断言启动失败的时机
        _events.Add("start");
        if (OnStart is not null)
        {
            await OnStart(services, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _events.Add("stop");
        // 先记下事件再执行注入的行为，注入的行为抛出时事件已经留下
        if (OnStop is not null)
        {
            await OnStop(cancellationToken).ConfigureAwait(false);
        }
    }
}
