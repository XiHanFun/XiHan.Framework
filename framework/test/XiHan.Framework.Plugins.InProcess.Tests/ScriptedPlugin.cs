// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Runtime.Loader;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Plugins.InProcess.Tests;

/// <summary>
/// 按配置在启动、停止或释放时出错的进程内插件
/// </summary>
/// <remarks>
/// 测试把本程序集的副本放进几个插件目录，各写一份清单。经过的每一步记进宿主进程共享的队列，队列放在 <see cref="AppContext"/> 数据里，槽名从配置 <c>Script:Slot</c> 读。出错的方式从配置 <c>Script:&lt;清单 ID&gt;:&lt;start|stop|dispose&gt;</c> 读：<c>wait</c> 等到被取消，<c>cancel</c> 抛出与宿主的取消无关的 <see cref="OperationCanceledException"/>，<c>throw</c> 抛出别的异常，没有写就正常完成
/// </remarks>
public sealed class ScriptedPlugin : IPlugin
{
    /// <summary>
    /// 出错的方式，取自配置
    /// </summary>
    private PluginContext? _context;

    /// <summary>
    /// 记录步骤的队列
    /// </summary>
    /// <remarks>
    /// 配置时就取好：没有被宿主卸载的加载上下文要到回收时才触发卸载事件，那时用例已经结束、槽已经清空
    /// </remarks>
    private ConcurrentQueue<string>? _steps;

    /// <inheritdoc />
    /// <remarks>
    /// 同一个类型充当几个插件：清单取自程序集旁边的文件
    /// </remarks>
    public Manifest Manifest { get; } = ManifestReader.ReadFile(Path.Combine(Path.GetDirectoryName(typeof(ScriptedPlugin).Assembly.Location)!, ManifestReader.FileName)).ValueOrThrow();

    /// <inheritdoc />
    public void Configure(PluginContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
        _steps = (ConcurrentQueue<string>)AppContext.GetData(context.Configuration["Script:Slot"]!)!;
        context.Services.AddSingleton(_ => new Resource(this));
        // 宿主发起卸载时运行时同步触发
        AssemblyLoadContext.GetLoadContext(typeof(ScriptedPlugin).Assembly)!.Unloading += _ => Record("unloaded");
    }

    /// <inheritdoc />
    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        // 容器里要有建好的对象，释放容器才看得出来
        services.GetRequiredService<Resource>();
        Record("starting");
        await ActAsync("start", cancellationToken);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Record("stopping");
        await ActAsync("stop", cancellationToken);
    }

    /// <summary>
    /// 按配置的方式完成这一步
    /// </summary>
    /// <param name="step">哪一步</param>
    /// <param name="cancellationToken">宿主给的取消令牌</param>
    private async Task ActAsync(string step, CancellationToken cancellationToken)
    {
        switch (_context!.Configuration[$"Script:{Manifest.Id}:{step}"])
        {
            case "wait":
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                break;
            case "cancel":
                throw new OperationCanceledException($"The plugin gave up on its own during '{step}'.");
            case "throw":
                throw new InvalidOperationException($"The plugin failed during '{step}'.");
            default:
                break;
        }
    }

    /// <summary>
    /// 记下走到了哪一步
    /// </summary>
    /// <param name="step">哪一步</param>
    private void Record(string step) => _steps!.Enqueue($"{Manifest.Id} {step}");

    /// <summary>
    /// 插件容器里需要释放的对象
    /// </summary>
    /// <param name="plugin">所属的插件</param>
    private sealed class Resource(ScriptedPlugin plugin) : IAsyncDisposable
    {
        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            plugin.Record("disposed");
            await plugin.ActAsync("dispose", CancellationToken.None);
        }
    }
}
