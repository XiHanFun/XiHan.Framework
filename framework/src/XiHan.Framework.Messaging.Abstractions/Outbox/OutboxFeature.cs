// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Messaging.Abstractions.Outbox;

/// <summary>
/// 事务性发件箱特性
/// </summary>
/// <remarks>
/// 需要 <c>messaging.queue@1</c> 与 <c>persistence.relational@1</c>；把 <see cref="IMessagePublisher"/> 换成 <see cref="OutboxPublisher"/>（Provider 提供延迟投递时把 <see cref="IMessageScheduler"/> 换成 <see cref="OutboxScheduler"/>，ADR-0366），登记 <see cref="OutboxMessage"/> 实体，启动后运行投递循环。投递循环是发布的后半段、不消费，在每个节点上运行，不看节点角色（RFC-0009「投递」第 8 条，ADR-0370）。
/// 健康项 <see cref="HealthName"/> 按 <see cref="OutboxOptions.HealthProbeInterval"/> 周期数一遍发件箱：该投递的未投递行数或最老一条的等待时间超过阈值、或死信行数超过阈值时 Degraded，读不出时同样 Degraded；死信用 <see cref="OutboxDeadLetters"/> 重投（ADR-0272）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class OutboxFeature : IHostedFeature, IDisposable
{
    /// <summary>
    /// 健康项名：发件箱的积压与死信是否在阈值之内
    /// </summary>
    public const string HealthName = "messaging.outbox.backlog";

    /// <summary>
    /// 正在运行的投递循环
    /// </summary>
    /// <remarks>
    /// 启动时建出，停止时在宿主给的期限内等它结束
    /// </remarks>
    private BackgroundLoop? _loop;

    /// <summary>
    /// 启动时起循环的健康探针，停止时结束它
    /// </summary>
    private PeriodicHealthContributor? _health;

    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.messaging.outbox",
        Package = "XiHan.Framework.Messaging.Abstractions",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Stable,
        Kind = ManifestKind.Capability,
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(MessagingCapabilities.Queue, MessagingCapabilities.Version),
            new CapabilityRequirement(PersistenceCapabilities.Relational, PersistenceCapabilities.Version),
        ],
        Contributes = new Contributions
        {
            Config = new ConfigContribution(OutboxOptions.ConfigurationSection),
            Health = [HealthName],
        },
        Entry = typeof(OutboxFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = OutboxOptions.FromConfiguration(context.Configuration);
        context.Services.AddSingleton(options);
        context.Services.AddRepository<OutboxMessage, Guid>();
        // 用 Replace 而不是 TryAdd：Provider 已注册的 DirectPublisher 必须让位给发件箱发布者
        context.Services.Replace(ServiceDescriptor.Scoped<IMessagePublisher, OutboxPublisher>());
        // 排期同理，但只在 Provider 提供了延迟投递（已注册排期入口）时替换：发件箱不替不提供它的 Provider 补上这项能力
        if (context.Services.Any(static descriptor => descriptor.ServiceType == typeof(IMessageScheduler)))
        {
            context.Services.Replace(ServiceDescriptor.Scoped<IMessageScheduler, OutboxScheduler>());
        }

        // 投递循环、健康探针与死信重投共用一份库的清单：分片清单只读一份，三处覆盖的库总是同一批
        context.Services.TryAddSingleton(static sp => new OutboxDatabases(sp, sp.GetRequiredService<OutboxOptions>(), sp.GetRequiredService<TimeProvider>()));
        context.Services.TryAddSingleton(static sp => new OutboxDispatcher(sp.GetRequiredService<OutboxDatabases>(), sp.GetRequiredService<IMessageBroker>(), sp.GetRequiredService<OutboxOptions>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>()));
        context.Services.TryAddSingleton(static sp => new OutboxDeadLetters(sp.GetRequiredService<OutboxDatabases>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>()));
        context.Services.TryAddSingleton(static sp => new OutboxBacklogProbe(sp.GetRequiredService<OutboxDatabases>(), sp.GetRequiredService<OutboxOptions>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>().CreateLogger<OutboxBacklogProbe>()));
        // 健康项按名字作键登记：周期探测缓存状态，条目的数据由探针最近一次数出的数字补上
        context.Services.AddKeyedSingleton(HealthName, (sp, _) => new PeriodicHealthContributor(HealthName, sp.GetRequiredService<OutboxBacklogProbe>().ProbeAsync, options.HealthProbeInterval, sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILoggerFactory>()));
        context.Services.AddSingleton<IHealthContributor>(static sp => new OutboxHealth(sp.GetRequiredKeyedService<PeriodicHealthContributor>(HealthName), sp.GetRequiredService<OutboxBacklogProbe>()));
    }

    /// <inheritdoc />
    public async Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        // 不看 worker 角色：发件箱里的行是本节点发布的消息，投递是发布的后半段；只在 worker 节点上投递的话，
        // 只有 http 节点、或发件箱表不共享（内存持久化）的部署里消息永远发不出去，「发布照常」就不成立
        _loop = BackgroundLoop.Continuous("messaging.outbox", services.GetRequiredService<OutboxDispatcher>().RunAsync, services.GetRequiredService<ILoggerFactory>());
        _loop.Start();
        _health = services.GetRequiredKeyedService<PeriodicHealthContributor>(HealthName);
        await _health.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 先停健康探针再停投递循环；没有启动过或已经停止的跳过
        if (_health is not null)
        {
            await _health.StopAsync(cancellationToken).ConfigureAwait(false);
            _health = null;
        }

        // 循环没有启动过或已经停止：不再停一次
        if (_loop is null)
        {
            return;
        }

        // 在停止令牌内等正在投递的一轮退出，再释放循环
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
