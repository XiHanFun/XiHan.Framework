// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using Wasmtime;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Wasm.Tests.Fixtures;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.Wasm.Tests;

/// <summary>
/// 中间件钩子失败时调用的结果
/// </summary>
/// <remarks>
/// <c>spec/plugin/wasm.md</c> §6「失败即关闭」（ADR-0355）：钩子的失败与操作调用的同一种失败给出同样的码（§2、§5），陷阱与返回 <c>0</c> 是 <c>PLUGINS_UNEXPECTED_002</c>，超时是 <c>KERNEL_TIMEOUT_001</c>；before 钩子失败时不进入下游。应答读不出的那一种见 <see cref="WasmMessageJsonTextTests"/>
/// </remarks>
public sealed class WasmMiddlewareFailureTests : IDisposable
{
    /// <summary>
    /// 插件工作目录的根
    /// </summary>
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("xihan-wasm-work-");

    /// <inheritdoc />
    public void Dispose()
    {
        try
        {
            _work.Delete(recursive: true);
        }
        catch (IOException)
        {
            // 留给系统清理临时目录
        }
    }

    [Theory]
    [InlineData("unreachable", nameof(TrapCode.Unreachable))]
    [InlineData("(i64.const 0)", "'xihan_middleware' returned no response")]
    public async Task AHookThatCrashes_ClosesTheCall_AsACrash(string body, string trap)
    {
        using var plugin = WatPlugin.WithMiddlewareBody(Guard(), body);
        await using var host = await StartAsync(plugin);

        var response = await CallAsync(host);

        // 与操作调用陷阱或返回 0 相同（wasm.md §5）：不是 PLUGINS_UNAVAILABLE_001
        var error = response.Outcome.Error;
        Assert.Equal((PluginErrors.Crashed, PluginMessages.ModuleTrapped), (error?.Code, error?.MessageKey));
        Assert.Equal((WatPlugin.PluginId, trap), (error!.Details!["id"], error.Details["trap"]));
    }

    [Fact]
    public async Task AnAfterHookThatCrashes_TurnsTheSuccessfulCallIntoTheCrash()
    {
        // 第一次（before）回 CONTINUE、下游成功，第二次（after）陷阱
        const string body = "(global.set $calls (i32.add (global.get $calls) (i32.const 1))) (if (result i64) (i32.eq (global.get $calls) (i32.const 1)) (then {continue}) (else unreachable))";
        using var plugin = WatPlugin.WithMiddlewareBody(Guard(), body, "(global $calls (mut i32) (i32.const 0))");
        await using var host = await StartAsync(plugin);

        var response = await CallAsync(host);

        // after 只观察，但失败即关闭：下游成功时结果改为钩子的失败
        var error = response.Outcome.Error;
        Assert.Equal((PluginErrors.Crashed, PluginMessages.ModuleTrapped), (error?.Code, error?.MessageKey));
        Assert.Equal(nameof(TrapCode.Unreachable), error!.Details!["trap"]);
    }

    [Fact]
    public async Task AHookThatRunsPastTheMiddlewareTimeout_ClosesTheCall_AsATimeout()
    {
        using var plugin = WatPlugin.WithMiddlewareBody(Guard(), "(loop $spin (br $spin)) (i64.const 0)");
        await using var host = await StartAsync(plugin, ("XiHan:Plugins:Wasm:MiddlewareTimeoutMilliseconds", "200"));

        var response = await CallAsync(host);

        // 宿主按中间件时限中断（epoch 中断），与操作调用超时相同（wasm.md §5）
        var error = response.Outcome.Error;
        Assert.Equal((KernelErrors.DeadlineExceeded, KernelMessages.DeadlineExceeded), (error?.Code, error?.MessageKey));
    }

    /// <summary>
    /// 清单里的一个 Observe 阶段中间件
    /// </summary>
    private static JsonArray Guard() => new(new JsonObject { ["middleware"] = "guard", ["stage"] = "observe" });

    /// <summary>
    /// 装配只带这个插件的宿主
    /// </summary>
    /// <param name="plugin">插件</param>
    /// <param name="settings">额外的配置</param>
    private Task<TestHost> StartAsync(WatPlugin plugin, params (string Key, string Value)[] settings)
    {
        var configuration = new List<KeyValuePair<string, string?>>
        {
            new("XiHan:Plugins:Wasm:Directories:0", plugin.Directory),
            new("XiHan:Plugins:Wasm:WorkDirectory", _work.FullName),
        };
        // 测超时的用例自己给时限，其余的用放宽的
        if (!settings.Any(static setting => setting.Key == EchoWasmPluginHost.AmpleMiddlewareTimeout.Key))
        {
            configuration.Add(EchoWasmPluginHost.AmpleMiddlewareTimeout);
        }

        configuration.AddRange(settings.Select(static setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        return TestHost.StartAsync(static b => b.UseFeature<WasmPluginsFeature>(), configuration);
    }

    /// <summary>
    /// 调用插件唯一的操作
    /// </summary>
    private static async Task<OperationResponse> CallAsync(TestHost host)
        => await host.InvokeOperationRawAsync(new OperationRequest(WatPlugin.Operation, "{}"u8.ToArray()));
}
