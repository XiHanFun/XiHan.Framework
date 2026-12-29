// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// Wasm 插件的工作目录：缺省按用户分开（ADR-0207），备不出来只让这个插件失败
/// </summary>
/// <remarks>
/// 安全审查 S-37：原先缺省是临时目录下名字固定的 <c>xihan-plugins-wasm</c>；目录的权限核对与进程外宿主共用，测试在进程外宿主那边
/// </remarks>
public sealed class WasmWorkDirectoryTests
{
    [Fact]
    public void DefaultRoot_IsPerUser_NotAFixedNameInTheSharedTemp()
    {
        var temp = Path.GetFullPath(Path.GetTempPath());

        Assert.NotEqual(Path.Combine(temp, "xihan-plugins-wasm"), new WasmPluginOptions().ResolveWorkDirectory());
        Assert.StartsWith(Path.Combine(temp, "xihan-plugins-wasm-"), new WasmPluginOptions().ResolveWorkDirectory(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task WorkDirectoryThatCannotBeCreated_FailsTheConfigureStep_AndIsRetriedWithBackoff()
    {
        // 工作目录的位置上是一个文件：目录建不出来。修之前异常穿出发现，整个宿主起不来
        var root = Directory.CreateTempSubdirectory("xihan-plugin-work-");
        var blocked = Path.Combine(root.FullName, WatPlugin.PluginId);
        await File.WriteAllTextAsync(blocked, "not a directory");
        try
        {
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
            using var logs = new LogCapture();
            using var plugin = WatPlugin.Custom(string.Empty, "{ok}");
            await using var host = await TestHost.StartAsync(
                static b => b.UseFeature<WasmPluginsFeature>(),
                [new("XiHan:Plugins:Wasm:Directories:0", plugin.Directory), new("XiHan:Plugins:Wasm:WorkDirectory", root.FullName), new("XiHan:Plugins:Wasm:EpochIntervalMilliseconds", "5")],
                s => s.AddSingleton<TimeProvider>(clock).AddSingleton<ILoggerFactory>(new LoggerFactory([logs])));
            var plugins = EchoWasmPluginHost.PluginHost(host);

            // 宿主照常启动，只有这个插件停在 Failed：实例已丢弃，错误不带路径，完整异常进日志
            var failed = plugins.FindStatus(WatPlugin.PluginId).ValueOrThrow();
            Assert.Equal(LifecycleState.Failed, failed.Status.State);
            Assert.Equal((PluginErrors.Unexpected, "configure"), (failed.Status.Error?.Code, failed.Status.Error?.Details?["phase"]));
            Assert.DoesNotContain(root.Name, failed.Status.Error!.ToString(), StringComparison.Ordinal);
            Assert.Null(failed.AbiVersion);
            Assert.Contains(logs.Entries, static e => e.Level == LogLevel.Error && e.Exception is IOException && e.Message.Contains("work directory", StringComparison.Ordinal));

            // 挪开文件，推过退避：后台重建照常配置并启动
            File.Delete(blocked);
            Assert.True(await EchoWasmPluginHost.WaitUntilAsync(() =>
            {
                if (plugins.FindStatus(WatPlugin.PluginId).ValueOrThrow().Restarts == 0)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                }

                return plugins.FindStatus(WatPlugin.PluginId).ValueOrThrow().Status.State == LifecycleState.Ready;
            }, TimeSpan.FromSeconds(20)));
            Assert.True(Directory.Exists(blocked));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
