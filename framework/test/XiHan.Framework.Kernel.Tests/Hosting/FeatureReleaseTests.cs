// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Tests.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Kernel.Tests.Hosting;

/// <summary>
/// 内核释放它装配过的特性
/// </summary>
/// <remarks>
/// 特性在 <see cref="IFeature.Configure"/> 里就可能占住资源（如插件宿主启动的进程）。构建失败时没有应用，随构建释放；构建成功后随应用释放，不论启动到哪一步
/// </remarks>
public sealed class FeatureReleaseTests
{
    /// <summary>
    /// 排在最前面的特性的清单 ID
    /// </summary>
    private const string First = "xihan.test.a";

    /// <summary>
    /// 依赖 <see cref="First"/> 的特性的清单 ID
    /// </summary>
    private const string Second = "xihan.test.b";

    /// <summary>
    /// 依赖 <see cref="Second"/> 的特性的清单 ID
    /// </summary>
    private const string Third = "xihan.test.c";

    /// <summary>
    /// 按发生顺序记录的事件
    /// </summary>
    private readonly List<string> _log = [];

    [Fact]
    public void Build_WhenAFeatureFailsToConfigure_ReleasesTheConfiguredOnesInReverse_IncludingItself()
    {
        var failing = Releasable(Second, requires: "test.a@1", provides: "test.b@1", onConfigure: static _ => throw new FrameworkException("TESTS_VALIDATION_001", "The feature cannot be configured."));
        var never = Releasable(Third, requires: "test.b@1");

        var exception = Assert.Throws<FrameworkException>(() => Hosts.BuildApp(b => b.UseFeature(new DisposableFeature(Manifests.Create(First, ["test.a@1"]), _log)).UseFeature(failing).UseFeature(never)));

        // 抛出的特性可能已经占住一部分资源，也要释放；还没轮到配置的不动
        Assert.Equal("TESTS_VALIDATION_001", exception.Code);
        Assert.Equal([$"configure:{First}", $"configure:{Second}", $"dispose-async:{Second}", $"dispose:{First}"], _log);
    }

    [Fact]
    public void Build_WhenACheckAfterTheAssemblyFails_ReleasesEveryFeature()
    {
        // 操作引用了没登记的权限码：全部特性配置完之后才核对得出来
        var feature = Releasable(First, onConfigure: static ctx => ctx.AddOperation<EchoOperation, EchoRequest, EchoResponse>(
            new(EchoOperation.Contract.Id) { Permission = "echoes.missing" },
            EchoJsonContext.Default.EchoRequest,
            EchoJsonContext.Default.EchoResponse));

        var exception = Assert.Throws<FrameworkException>(() => Hosts.BuildApp(b => b.UseFeature(feature)));

        Assert.Equal(KernelErrors.UnregisteredPermission, exception.Code);
        Assert.Equal([$"configure:{First}", $"dispose-async:{First}"], _log);
    }

    [Fact]
    public void Build_WhenAReleaseFails_ReleasesTheRest_AndKeepsTheOriginalException()
    {
        var first = Releasable(First, provides: "test.a@1");
        var second = Releasable(Second, requires: "test.a@1", provides: "test.b@1", onRelease: static () => throw new InvalidOperationException("The release failed."));
        var third = Releasable(Third, requires: "test.b@1", onConfigure: static _ => throw new FrameworkException("TESTS_VALIDATION_001", "The feature cannot be configured."));

        var exception = Assert.Throws<FrameworkException>(() => Hosts.BuildApp(b => b.UseFeature(first).UseFeature(second).UseFeature(third)));

        // 原来的异常照常抛出，释放失败的原因按清单 ID 附在它上面
        Assert.Equal("TESTS_VALIDATION_001", exception.Code);
        Assert.Equal([$"dispose-async:{Third}", $"dispose-async:{Second}", $"dispose-async:{First}"], _log.Skip(3));
        Assert.Equal("The release failed.", Assert.IsType<InvalidOperationException>(exception.Data[Second]).Message);
    }

    [Fact]
    public void Build_CalledAgain_DoesNotReleaseTheFeaturesOfTheBuiltApp()
    {
        var builder = new AppBuilder(new ServiceCollection(), Hosts.Configuration()).UseFeature(Releasable(First));
        builder.Build();

        Assert.Throws<FrameworkException>(() => builder.Build());

        Assert.Equal([$"configure:{First}"], _log);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Host_WhenStartupFails_ReleasesEveryFeature_IncludingTheOnesThatNeverStarted(bool inStartupCheck)
    {
        // 启动失败有两处：启动核对不过时一个特性都没启动；前面的特性启动失败时后面的没启动
        var failing = Releasable(
            First,
            provides: "test.a@1",
            onConfigure: ctx =>
            {
                if (inStartupCheck)
                {
                    ctx.AddStartupCheck(static _ => throw new FrameworkException("TESTS_VALIDATION_001", "The startup check failed."));
                }
            },
            onStart: static () => throw new InvalidOperationException("The feature cannot start."));
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.AddXiHan(b => b.UseFeature(failing).UseFeature(Releasable(Second, requires: "test.a@1")));
        var host = builder.Build();

        await Assert.ThrowsAsync<FrameworkException>(() => host.StartAsync(TestContext.Current.CancellationToken));
        // 通用宿主启动失败后直接释放，不经过停止
        host.Dispose();

        Assert.DoesNotContain(_log, static e => e.StartsWith("stop:", StringComparison.Ordinal));
        Assert.Equal([$"dispose-async:{Second}", $"dispose-async:{First}"], _log.TakeLast(2));
    }

    [Fact]
    public async Task Host_AfterANormalStop_ReleasesEachFeatureOnce()
    {
        var (provider, app) = Hosts.BuildApp(b => b.UseFeature(Releasable(First)));
        await app.StartAsync(TestContext.Current.CancellationToken);
        await app.StopAsync(TestContext.Current.CancellationToken);

        await provider.DisposeAsync();
        await app.DisposeAsync();
        app.Dispose();

        Assert.Equal([$"configure:{First}", $"start:{First}", $"stop:{First}", $"dispose-async:{First}"], _log);
    }

    [Fact]
    public async Task Host_WhenAReleaseFails_LogsIt_AndReleasesTheRest()
    {
        using var logs = new LogCapture();
        var (provider, _) = Hosts.BuildApp(b =>
        {
            b.Services.AddSingleton<ILoggerFactory>(logs);
            b.UseFeature(Releasable(First, provides: "test.a@1")).UseFeature(Releasable(Second, requires: "test.a@1", onRelease: static () => throw new InvalidOperationException("The release failed.")));
        });

        await provider.DisposeAsync();

        Assert.Equal([$"dispose-async:{Second}", $"dispose-async:{First}"], _log.Skip(2));
        var entry = Assert.Single(logs.Entries, static e => e.Level == LogLevel.Error);
        Assert.Contains(Second, entry.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(entry.Exception);
    }

    /// <summary>
    /// 创建把事件记进 <see cref="_log"/> 的特性
    /// </summary>
    /// <param name="id">清单 ID</param>
    /// <param name="provides">提供的能力；缺省不提供</param>
    /// <param name="requires">依赖的能力，用来固定装配顺序；缺省没有依赖</param>
    /// <param name="onConfigure">配置时执行的行为</param>
    /// <param name="onStart">启动时执行的行为</param>
    /// <param name="onRelease">释放时执行的行为</param>
    /// <returns>特性</returns>
    private ReleasableFeature Releasable(string id, string? provides = null, string? requires = null, Action<FeatureContext>? onConfigure = null, Action? onStart = null, Action? onRelease = null)
        => new(Manifests.Create(id, provides is null ? null : [provides], requires is null ? null : [requires]), _log) { OnConfigure = onConfigure, OnStart = onStart, OnRelease = onRelease };
}
