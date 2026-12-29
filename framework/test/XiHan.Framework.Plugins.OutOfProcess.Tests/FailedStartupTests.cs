// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests;

/// <summary>
/// 应用启动失败时，配置阶段启动的插件进程一并停掉
/// </summary>
/// <remarks>
/// 插件在特性的 <see cref="IFeature.Configure"/> 里就启动并握手。之后不论在哪一步失败，特性都没有机会走到 <see cref="IHostedFeature.StopAsync"/>，插件进程由内核释放特性时停掉
/// </remarks>
public sealed class FailedStartupTests
{
    [Fact]
    public async Task ALaterFeatureFailingToConfigure_StopsThePluginProcess()
    {
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        IReadOnlyList<int> running = [];

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => EchoPluginHost.StartAsync(b => b.UseFeature(Later(_ =>
        {
            running = copy.RunningProcesses();
            throw new FrameworkException("TESTS_VALIDATION_001", "The feature cannot be configured.");
        })), directory: copy.Directory));

        Assert.Equal("TESTS_VALIDATION_001", exception.Code);
        // 失败时插件进程确实在运行，抛出之后一个都不剩
        Assert.Single(running);
        Assert.Empty(copy.RunningProcesses());
    }

    [Fact]
    public async Task AFailedStartupCheck_StopsThePluginProcess()
    {
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        IReadOnlyList<int> running = [];

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => EchoPluginHost.StartAsync(b => b.UseFeature(Later(ctx => ctx.AddStartupCheck(_ =>
        {
            running = copy.RunningProcesses();
            throw new FrameworkException("TESTS_VALIDATION_001", "The startup check failed.");
        }))), directory: copy.Directory));

        Assert.Equal("TESTS_VALIDATION_001", exception.Code);
        Assert.Single(running);
        Assert.Empty(copy.RunningProcesses());
    }

    [Fact]
    public async Task ThePluginHostFailingToAttach_StopsThePluginProcess()
    {
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        IReadOnlyList<int> running = [];
        // 宿主的同名目录里同一个键是另一种说法：插件宿主附着到容器时才发现，它自己启动失败
        var conflicting = new MessageCatalog("echo", new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en-US"] = new Dictionary<string, string> { ["echo.text.empty"] = "The host words it differently." },
        });

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => EchoPluginHost.StartAsync(
            b => b.UseFeature(Later(ctx => ctx.AddStartupCheck(_ => running = copy.RunningProcesses()))),
            directory: copy.Directory,
            services: s => s.AddMessageCatalog(conflicting)));

        // 启动失败的是插件宿主特性自己，原因是目录冲突
        Assert.Contains("xihan.plugins.outofprocess", exception.Message, StringComparison.Ordinal);
        Assert.Equal(LocalizationErrors.DuplicateCatalog, Assert.IsType<FrameworkException>(exception.InnerException).Code);
        Assert.Single(running);
        Assert.Empty(copy.RunningProcesses());
    }

    /// <summary>
    /// 创建排在插件特性之后配置的特性
    /// </summary>
    /// <param name="onConfigure">配置时执行的行为</param>
    /// <returns>特性</returns>
    private static StubFeature Later(Action<FeatureContext> onConfigure)
        => new(TestManifests.Create("xihan.tests.later", requires: [$"{OutOfProcessPluginsFeature.Capability}@1"])) { OnConfigure = onConfigure };
}
