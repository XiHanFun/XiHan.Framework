// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Auditing.Abstractions;
using XiHan.Framework.Auditing.Abstractions.Trail;
using XiHan.Framework.Auditing.Database.Trail;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Diagnostics;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Persistence.Abstractions;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Auditing.Database;

/// <summary>
/// 数据库审计的能力包入口
/// </summary>
/// <remarks>
/// 提供 <c>auditing.trail@1</c>，依赖 <c>persistence.relational@1</c>。装配后顶替默认的内存审计：被选中时把 <see cref="DatabaseAuditTrail"/> 绑定为接收器与查询并挂上审计中间件；启动后运行后台刷写循环，停止时先把队列里剩余的事件刷完
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class DatabaseAuditingFeature : IHostedFeature, IDisposable
{
    /// <summary>
    /// 启动后保存的审计存储，供停止时刷写
    /// </summary>
    private DatabaseAuditTrail? _trail;

    /// <summary>
    /// 正在运行的刷写循环
    /// </summary>
    /// <remarks>
    /// 启动时建出，停止时在宿主给的期限内等它结束
    /// </remarks>
    private BackgroundLoop? _loop;

    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.auditing.database",
        Package = "XiHan.Framework.Auditing.Database",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(AuditingCapabilities.Trail, AuditingCapabilities.Version)],
        Requires =
        [
            new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version),
            new CapabilityRequirement(PersistenceCapabilities.Relational, PersistenceCapabilities.Version),
        ],
        Contributes = new Contributions { Config = new ConfigContribution(AuditingOptions.ConfigurationSection) },
        Entry = typeof(DatabaseAuditingFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Services.AddMessageCatalog(AuditingMessages.Catalog);
        context.Services.AddSingleton(DatabaseAuditingOptions.FromConfiguration(context.Configuration));
        context.Services.AddRepository<AuditRecord, Guid>();
        context.Services.AddSingleton<DatabaseAuditTrail>();
        if (context.Node.IsSelectedFor(AuditingCapabilities.Trail))
        {
            // 特性在内核的默认注册之前配置，所以 TryAdd 能先于丢弃实现占住 IAuditSink
            context.Services.TryAddSingleton<IAuditSink>(static sp => sp.GetRequiredService<DatabaseAuditTrail>());
            context.Services.TryAddSingleton<IAuditTrail>(static sp => sp.GetRequiredService<DatabaseAuditTrail>());
            context.AddAuditing();
        }
    }

    /// <inheritdoc />
    public Task StartAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        _trail = services.GetRequiredService<DatabaseAuditTrail>();
        _loop = BackgroundLoop.Continuous("auditing.database.flush", _trail.RunAsync, services.GetRequiredService<ILoggerFactory>());
        _loop.Start();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        // 没有启动过，或循环已经停过：没有可停的
        if (_trail is null || _loop is null)
        {
            return;
        }

        // 只在宿主给的期限内等循环这一批刷完；等不及时下面的刷写与它在刷写互斥上排队，按同一个期限失败
        await _loop.StopAsync(cancellationToken).ConfigureAwait(false);
        _loop.Dispose();
        _loop = null;
        // 停止信号只停循环，不丢事件：先停止接收，再把队列里剩余的事件刷完；之后到达的事件按丢弃计数
        _trail.Complete();
        await _trail.FlushAsync(cancellationToken).ConfigureAwait(false);
        _trail = null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _loop?.Dispose();
        _loop = null;
    }
}
