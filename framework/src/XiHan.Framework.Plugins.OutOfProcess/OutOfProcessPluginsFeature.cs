// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Handlers;
using XiHan.Framework.Plugins.OutOfProcess.Runtime;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Plugins.Protocol.Proxies;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Plugins.OutOfProcess;

/// <summary>
/// 进程外插件宿主特性
/// </summary>
/// <remarks>
/// 配置阶段按 <c>XiHan:Plugins:OutOfProcess:Directories</c> 发现插件（启动进程并握手），把声明的操作登记为代理操作、消息目录以清单 ID 为归属注册进容器、事件订阅接进容器；启动阶段启动回调服务器与 <c>onStartup</c> 的插件；停止阶段停止全部插件
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class OutOfProcessPluginsFeature : IHostedFeature, IAsyncDisposable
{
    /// <summary>
    /// 提供的能力
    /// </summary>
    public const string Capability = "plugins.out-of-process";

    /// <summary>
    /// 配置阶段创建的宿主
    /// </summary>
    private OutOfProcessPluginHost? _host;

    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.plugins.outofprocess",
        Package = "XiHan.Framework.Plugins.OutOfProcess",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Provides = [new CapabilityDeclaration(Capability, 1)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions { Config = new ConfigContribution(OutOfProcessPluginOptions.ConfigurationSection) },
        Entry = typeof(OutOfProcessPluginsFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.AddMessageCatalog(PluginMessages.Catalog);
        var options = OutOfProcessPluginOptions.FromConfiguration(context.Configuration);
        var kernel = KernelOptions.FromConfiguration(context.Configuration);
        var localization = LocalizationOptions.FromConfiguration(context.Configuration);
        // 容器尚未构建：先用空日志，附着时换成宿主的日志工厂
        // 绑定根目录取应用的那一个：下发给插件的绑定与内核按同一套来源解析（ADR-0268）
        var host = new OutOfProcessPluginHost(options, context.Configuration, TimeProvider.System, NullLoggerFactory.Instance, kernel.StopTimeout, localization.DefaultLocale, context.ServiceBindingRoot);
        host.UseRegistry(context.Operations);
        _host = host;

        var subscribed = new HashSet<MessageSubscription>();
        foreach (var directory in options.Directories)
        {
            // 发现失败的插件留在宿主里以 Failed 上报，不阻止应用启动
            if (!host.Discover(directory).TryGetValue(out var runtime) || runtime.Handshake is null)
            {
                continue;
            }

            // 代理操作与权限码进登记表、目录按归属注册、订阅接进容器；登记不进去是配置错误，启动失败
            PluginContributions.Configure<PluginEventHandler>(context, subscribed, runtime.Manifest, runtime.Handshake, runtime);
        }

        context.Services.AddSingleton(host);
        context.Services.AddSingleton<IPluginHost>(host);
        context.Services.AddSingleton<IHealthContributor>(host);
    }

    /// <inheritdoc />
    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
        => (_host ?? throw new InvalidOperationException("The feature has not been configured.")).AttachAsync(services, cancellationToken);

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_host is { } host)
        {
            // 停止全部插件后整体释放：进程、回调服务器与同步原语都不再存活
            await host.StopAllAsync(cancellationToken).ConfigureAwait(false);
            await host.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 停止配置阶段启动的插件进程并释放宿主
    /// </summary>
    /// <remarks>
    /// 由内核调用。正常停止过的已经释放，什么都不做；应用启动失败时没有人调用 <see cref="StopAsync"/>，插件进程在这里停掉
    /// </remarks>
    public ValueTask DisposeAsync() => _host?.DisposeAsync() ?? ValueTask.CompletedTask;
}
