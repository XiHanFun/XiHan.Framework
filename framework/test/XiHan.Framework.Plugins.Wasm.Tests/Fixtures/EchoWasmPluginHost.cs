// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Testing;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Plugins.Wasm.Tests.Fixtures;

/// <summary>
/// 以仓库里提交的 EchoWasmPlugin 产物目录启动测试宿主的辅助
/// </summary>
/// <remarks>
/// samples/EchoWasmPlugin/plugin
/// </remarks>
internal static class EchoWasmPluginHost
{
    /// <summary>
    /// 示例插件的清单 ID
    /// </summary>
    public const string PluginId = "xihan.samples.echowasm";

    /// <summary>
    /// 示例插件目录（含清单与 echo.wasm）
    /// </summary>
    public static string Directory { get; } = Path.Combine(FrameworkWorkspace.Root, "samples", "EchoWasmPlugin", "plugin");

    /// <summary>
    /// 放宽到 10 秒的中间件时限
    /// </summary>
    /// <remarks>
    /// 时限按真实时间算，排队与等线程都计入。缺省的 100 毫秒在 CPU 被别的测试占满时不够用，钩子会以 <c>KERNEL_TIMEOUT_001</c> 失败；不测超时的用例都用它
    /// </remarks>
    public static KeyValuePair<string, string?> AmpleMiddlewareTimeout { get; } = new("XiHan:Plugins:Wasm:MiddlewareTimeoutMilliseconds", "10000");

    /// <summary>
    /// 宿主配置：插件目录、授予的权限、短健康轮询、细 epoch 粒度与放宽的中间件时限
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string?>> Configuration(params (string Key, string Value)[] extra)
    {
        var values = new List<KeyValuePair<string, string?>>
        {
            new("XiHan:Plugins:Wasm:Directories:0", Directory),
            new("XiHan:Plugins:Wasm:Grants:xihan.samples.echowasm:0", "capability:kernel.pipeline"),
            // 清单的 XiHan:Echo 要授予才交给插件（ADR-0177）
            new("XiHan:Plugins:Wasm:Grants:xihan.samples.echowasm:1", "config:XiHan:Echo"),
            new("XiHan:Plugins:Wasm:HealthIntervalSeconds", "1"),
            new("XiHan:Plugins:Wasm:EpochIntervalMilliseconds", "5"),
            AmpleMiddlewareTimeout,
            new("XiHan:Echo:Greeting", "hello"),
        };
        values.AddRange(extra.Select(static e => new KeyValuePair<string, string?>(e.Key, e.Value)));
        return values;
    }

    /// <summary>
    /// 启动只装配 Wasm 插件特性的宿主
    /// </summary>
    public static Task<TestHost> StartAsync(Action<AppBuilder>? configure = null, params (string Key, string Value)[] extra)
        => TestHost.StartAsync(
            b =>
            {
                b.UseFeature<WasmPluginsFeature>();
                configure?.Invoke(b);
            },
            Configuration(extra));

    /// <summary>
    /// 经内核调用器调用一个操作，载荷为 JSON 文本
    /// </summary>
    public static async Task<OperationResponse> InvokeAsync(TestHost host, string operation, string json, IReadOnlyDictionary<string, string>? baggage = null)
        => await host.InvokeOperationRawAsync(new OperationRequest(operation, Encoding.UTF8.GetBytes(json)), baggage);

    /// <summary>
    /// 解析响应载荷
    /// </summary>
    public static JsonElement Payload(OperationResponse response)
        => JsonDocument.Parse(response.Payload).RootElement.Clone();

    /// <summary>
    /// 当前插件宿主
    /// </summary>
    public static WasmPluginHost PluginHost(TestHost host) => host.Services.GetRequiredService<WasmPluginHost>();

    /// <summary>
    /// 轮询直到条件成立或超时
    /// </summary>
    public static async Task<bool> WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(100);
        }

        return condition();
    }
}
