// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// 应用启动失败时，配置阶段建出的插件实例一并停掉
/// </summary>
public sealed class WasmFailedStartupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedStartup_StopsThePluginAndReleasesTheHost(bool inStartupCheck)
    {
        WasmPluginHost? plugins = null;
        var before = LifecycleState.Stopped;
        // 排在插件特性之后配置，从登记里取出它的宿主；失败发生在配置时或启动核对时
        var later = new StubFeature(TestManifests.Create("xihan.tests.later", requires: [$"{WasmPluginsFeature.Capability}@1"]))
        {
            OnConfigure = ctx =>
            {
                plugins = ctx.Services.Select(static d => d.ServiceType == typeof(WasmPluginHost) ? d.ImplementationInstance : null).OfType<WasmPluginHost>().Single();
                before = Assert.Single(plugins.Plugins).State;
                if (inStartupCheck)
                {
                    ctx.AddStartupCheck(static _ => Fail());
                    return;
                }

                Fail();
            },
        };

        var exception = await Assert.ThrowsAsync<FrameworkException>(() => EchoWasmPluginHost.StartAsync(b => b.UseFeature(later)));

        Assert.Equal("TESTS_VALIDATION_001", exception.Code);
        Assert.NotEqual(LifecycleState.Stopped, before);
        Assert.Equal(LifecycleState.Stopped, Assert.Single(plugins!.Plugins).State);
    }

    /// <summary>
    /// 让启动在这里失败
    /// </summary>
    private static void Fail() => throw new FrameworkException("TESTS_VALIDATION_001", "The startup failed.");
}
