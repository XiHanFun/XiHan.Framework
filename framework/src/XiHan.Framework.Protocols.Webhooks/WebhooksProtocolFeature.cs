// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Protocols.Webhooks.Inbound;
using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks;

/// <summary>
/// 入站 Webhook 协议适配器的能力包入口
/// </summary>
/// <remarks>
/// 提供 <c>protocols.webhooks@1</c>，只依赖 <c>kernel.hosting@1</c>；注册选项、消息目录、缺省的内存存储 <see cref="InMemoryInboundWebhookStore"/>（应用的存储先于本特性登记或以 <c>Replace</c> 替换即不用它）与 <see cref="WebhookReplayer"/>，启动时开始先存后应答方式的后台循环、停止时停下。接收方由应用 <c>services.AddWebhookReceiver&lt;T&gt;(kind)</c> 登记，端点由应用在路由阶段调用 <c>MapXiHanWebhooks()</c> 映射（RFC-0025）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class WebhooksProtocolFeature : IHostedFeature, IDisposable
{
    /// <summary>
    /// 后台循环名
    /// </summary>
    private const string LoopName = "protocols.webhooks.deferred";

    /// <summary>
    /// 先存后应答方式的后台循环
    /// </summary>
    /// <remarks>
    /// 启动后到停止前不为空
    /// </remarks>
    private BackgroundLoop? _loop;

    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.protocols.webhooks",
        Package = "XiHan.Framework.Protocols.Webhooks",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Protocol,
        Provides = [new CapabilityDeclaration(WebhooksProtocolCapabilities.Webhooks, WebhooksProtocolCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        // 清单只声明领域级配置节 XiHan:Protocols；本适配器读其下的 Webhooks 子节
        Contributes = new Contributions { Config = new ConfigContribution(WebhooksProtocolOptions.ConfigurationSection) },
        Entry = typeof(WebhooksProtocolFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.AddMessageCatalog(WebhooksMessages.Catalog);
        var options = WebhooksProtocolOptions.FromConfiguration(context.Configuration);
        context.Services.AddSingleton(options);
        // 缺省存储是有上限的内存环形缓冲；持久化的存储由应用提供
        context.Services.TryAddSingleton<IInboundWebhookStore>(_ => new InMemoryInboundWebhookStore(options.StoreCapacity));
        context.Services.TryAddSingleton(static sp => new WebhookReceiverTable(sp.GetServices<WebhookReceiverRegistration>()));
        context.Services.TryAddSingleton(sp => new WebhookProcessor(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<App>(),
            sp.GetRequiredService<WebhookReceiverTable>(),
            options,
            sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<ILoggerFactory>()));
        context.Services.TryAddSingleton(static sp => new WebhookReplayer(sp.GetRequiredService<WebhookProcessor>(), sp.GetRequiredService<ILoggerFactory>()));
    }

    /// <inheritdoc />
    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        var processor = services.GetRequiredService<WebhookProcessor>();
        _loop = BackgroundLoop.Continuous(LoopName, processor.RunDeferredAsync, services.GetRequiredService<ILoggerFactory>());
        _loop.Start();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 没有启动过或已经停过：没有循环要停
        if (_loop is null)
        {
            return;
        }

        // 只在宿主给的期限内等正在处理的那一条：还在队列里的留到下一次启动，进程退出则以重放补上
        await _loop.StopAsync(cancellationToken).ConfigureAwait(false);
        _loop.Dispose();
        _loop = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _loop?.Dispose();
        _loop = null;
    }
}
