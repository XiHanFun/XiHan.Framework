// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.InProcess.Tests;

/// <summary>
/// 加载被取消、停止或释放出错时，插件的资源照样放掉
/// </summary>
/// <remarks>
/// 以 <see cref="ScriptedPlugin"/> 记下每个插件走过的步骤：容器释放与加载上下文卸载都看得到
/// </remarks>
public sealed class InProcessPluginReleaseTests : IAsyncDisposable
{
    /// <summary>
    /// 插件记录步骤的队列
    /// </summary>
    private readonly ConcurrentQueue<string> _steps = new();

    /// <summary>
    /// 队列在 <see cref="AppContext"/> 数据里的槽名
    /// </summary>
    private readonly string _slot = "xihan.tests.script." + Guid.NewGuid().ToString("N");

    /// <summary>
    /// 本用例建的插件目录
    /// </summary>
    private readonly List<string> _directories = [];

    /// <summary>
    /// 把队列放进插件读得到的槽里
    /// </summary>
    public InProcessPluginReleaseTests() => AppContext.SetData(_slot, _steps);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        // 取消会在同一个调用栈上一路接着跑到这里，栈底还压着插件的方法：换到新的栈上，加载上下文才回收得掉
        await Task.Yield();
        AppContext.SetData(_slot, null);
        foreach (var directory in _directories)
        {
            DeleteQuietly(directory);
        }
    }

    [Fact]
    public async Task Load_CanceledWhileThePluginIsStarting_ReleasesWhatWasBuilt()
    {
        await using var host = CreateHost(("xihan.tests.a:start", "wait"));
        using var canceled = new CancellationTokenSource();

        var loading = host.LoadAsync(Source("xihan.tests.a"), canceled.Token);
        Assert.True(SpinWait.SpinUntil(() => _steps.Contains("xihan.tests.a starting"), TimeSpan.FromSeconds(10)));
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loading);
        Assert.Equal(["xihan.tests.a starting", "xihan.tests.a disposed", "xihan.tests.a unloaded"], _steps);
        Assert.Empty(host.Plugins);
    }

    [Fact]
    public async Task Load_OfAPluginThatCancelsOnItsOwn_IsALoadFailure_NotACancellation()
    {
        await using var host = CreateHost(("xihan.tests.a:start", "cancel"));

        var loaded = await host.LoadAsync(Source("xihan.tests.a"), CancellationToken.None);

        // 调用方没有取消：插件自己的超时与别的启动失败一样处理
        Assert.Equal(PluginErrors.LoadFailed, loaded.Error?.Code);
        Assert.Equal(["xihan.tests.a starting", "xihan.tests.a disposed", "xihan.tests.a unloaded"], _steps);
    }

    [Fact]
    public async Task Load_FailureWhileReleasing_KeepsTheOriginalError_AndStillUnloads()
    {
        await using var host = CreateHost(("xihan.tests.a:start", "throw"), ("xihan.tests.a:dispose", "throw"));

        var loaded = await host.LoadAsync(Source("xihan.tests.a"), CancellationToken.None);

        Assert.Equal("The plugin failed during 'start'.", loaded.Error?.Details?["reason"]);
        Assert.Equal(["xihan.tests.a starting", "xihan.tests.a disposed", "xihan.tests.a unloaded"], _steps);
    }

    [Theory]
    [InlineData("stop", "cancel")]
    [InlineData("stop", "throw")]
    [InlineData("dispose", "cancel")]
    [InlineData("dispose", "throw")]
    public async Task Dispose_WhenOnePluginFails_StillStopsAndReleasesTheOthers(string step, string failure)
    {
        var logs = new LogCapture();
        await using (var host = CreateHost(logs, ($"xihan.tests.a:{step}", failure)))
        {
            (await host.LoadAsync(Source("xihan.tests.a"), CancellationToken.None)).ValueOrThrow();
            (await host.LoadAsync(Source("xihan.tests.b"), CancellationToken.None)).ValueOrThrow();
            _steps.Clear();
        }

        Assert.Equal(["xihan.tests.a stopping", "xihan.tests.a disposed", "xihan.tests.a unloaded", "xihan.tests.b stopping", "xihan.tests.b disposed", "xihan.tests.b unloaded"], _steps);
        // 失败不再抛给释放宿主的一方，所以要留在日志里
        Assert.Equal("Plugin xihan.tests.a failed.", Assert.Single(logs.Entries, static entry => entry.Level == LogLevel.Error).Message);
    }

    [Fact]
    public async Task Unload_CanceledByTheCaller_ReleasesThePlugin_AndReportsTheCancellation()
    {
        await using var host = CreateHost(("xihan.tests.a:stop", "wait"));
        (await host.LoadAsync(Source("xihan.tests.a"), CancellationToken.None)).ValueOrThrow();
        _steps.Clear();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await host.UnloadAsync("xihan.tests.a", new CancellationTokenSource(TimeSpan.FromMilliseconds(50)).Token));

        Assert.Equal(["xihan.tests.a stopping", "xihan.tests.a disposed", "xihan.tests.a unloaded"], _steps);
        Assert.Empty(host.Plugins);
    }

    /// <summary>
    /// 以给定的出错方式创建宿主，不看日志
    /// </summary>
    /// <param name="script">每项是 <c>清单 ID:步骤</c> 与出错方式</param>
    /// <returns>宿主，由用例释放</returns>
    private InProcessPluginHost CreateHost(params (string Step, string Failure)[] script) => CreateHost(NullLoggerFactory.Instance, script);

    /// <summary>
    /// 以给定的出错方式创建宿主
    /// </summary>
    /// <param name="logs">宿主的日志</param>
    /// <param name="script">每项是 <c>清单 ID:步骤</c> 与出错方式</param>
    /// <returns>宿主，由用例释放</returns>
    private InProcessPluginHost CreateHost(ILoggerFactory logs, params (string Step, string Failure)[] script)
    {
        var pairs = script.Select(static item => new KeyValuePair<string, string?>("Script:" + item.Step, item.Failure)).Append(new("Script:Slot", _slot));
        #pragma warning disable IL2026, IL3050 // 测试进程不裁剪、不 AOT
        return new(new ConfigurationBuilder().AddInMemoryCollection(pairs).Build(), logs);
        #pragma warning restore IL2026, IL3050
    }

    /// <summary>
    /// 建一个 <see cref="ScriptedPlugin"/> 的插件目录
    /// </summary>
    /// <param name="id">清单 ID</param>
    /// <returns>插件来源，用例结束时删除目录</returns>
    private PluginSource Source(string id)
    {
        var directory = Path.Combine(Path.GetTempPath(), "xihan-plugin-script-" + Guid.NewGuid().ToString("N"));
        _directories.Add(directory);
        Directory.CreateDirectory(directory);
        var assembly = typeof(ScriptedPlugin).Assembly;
        File.Copy(assembly.Location, Path.Combine(directory, Path.GetFileName(assembly.Location)));
        File.WriteAllText(Path.Combine(directory, ManifestReader.FileName), ManifestReader.Write(new Manifest
        {
            Id = id,
            Package = assembly.GetName().Name,
            Version = "1.0.0",
            Primitives = 1,
            Stability = Stability.Experimental,
            Kind = ManifestKind.Plugin,
            Isolation = PluginIsolation.InProcess,
            Entry = typeof(ScriptedPlugin).FullName,
        }));
        return new PluginSource(directory, PluginPermissions.Empty);
    }

    /// <summary>
    /// 删除插件目录，删不掉就留给系统清理
    /// </summary>
    /// <remarks>
    /// 加载过的程序集要等加载上下文被回收才放开文件，所以删不掉时先回收再试
    /// </remarks>
    /// <param name="directory">插件目录</param>
    private static void DeleteQuietly(string directory)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // 卸载只是发起：上下文里的对象都回收、终结器跑完之后才真正卸下
                GC.Collect();
                GC.WaitForPendingFinalizers();
                // 机器忙时别的线程可能还没走出插件的代码，隔一会儿再试
                Thread.Sleep(50);
            }
        }
    }
}
