// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.CloudEvents;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Outbox;
using XiHan.Framework.Persistence.Abstractions.Repositories;
using XiHan.Framework.Persistence.InMemory;
using XiHan.Framework.Testing;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Messaging.Abstractions.Tests;

/// <summary>
/// 回放 <c>outbox-backlog.json</c>：发件箱健康项数的积压
/// </summary>
/// <remarks>
/// <c>messaging/outbox-backlog.json</c>（RFC-0009「发件箱」的健康项，ADR-0366）。每个用例起一个内存持久化的宿主，按创建时间把时钟拨到每一行的创建时刻写入它（仓储按时钟记创建时间），再把时钟拨到此刻，用健康项的探针数一遍，核对条数、最老一条的等待时间与死信条数
/// </remarks>
public sealed class OutboxBacklogVectorTests
{
    /// <summary>
    /// 向量里时刻的起点
    /// </summary>
    private static readonly DateTimeOffset _origin = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// 向量文件的内容
    /// </summary>
    private static readonly BacklogVectors _vectors = SpecVectors.Read<BacklogVectors>("messaging", "outbox-backlog.json");

    [Fact]
    public async Task Probe_CountsTheBacklogOfEveryCase()
    {
        Assert.NotEmpty(_vectors.Cases);
        var failures = new List<string>();
        foreach (var vector in _vectors.Cases)
        {
            var backlog = await CountAsync(vector);
            var oldest = backlog.OldestPendingAge is { } age ? (long?)age.TotalMilliseconds : null;
            if (backlog.Pending != vector.Pending || oldest != vector.OldestPendingMs || backlog.DeadLettered != vector.DeadLettered)
            {
                failures.Add($"{vector.Name}: pending {backlog.Pending}, oldest {oldest?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"} ms, dead-lettered {backlog.DeadLettered}; the vector has {vector.Pending}, {vector.OldestPendingMs?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"} ms and {vector.DeadLettered}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    /// <summary>
    /// 写入一个用例的行，在此刻数一遍
    /// </summary>
    private static async Task<OutboxBacklog> CountAsync(BacklogCase vector)
    {
        var clock = new SettableClock();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<InMemoryPersistenceFeature>(),
            [],
            services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddRepository<OutboxMessage, Guid>();
            });
        var index = 0;
        foreach (var row in vector.Rows.OrderBy(static r => r.CreatedAtMs))
        {
            clock.Now = _origin.AddMilliseconds(row.CreatedAtMs);
            var message = new OutboxMessage
            {
                Id = Guid.CreateVersion7(),
                Topic = "orders",
                Payload = CloudEventsFormat.Encode(new MessageEnvelope { Id = $"row-{index++}", Source = "/tests", Type = "orders.placed" }),
                NotBefore = At(row.NotBeforeMs),
                NextAttemptAt = At(row.NextAttemptAtMs),
                Attempts = row.Attempts,
                DispatchedAt = row.Dispatched ? clock.Now : null,
                DeadLetteredAt = row.DeadLettered ? clock.Now : null,
            };
            (await host.InvokeAsync(async ctx =>
            {
                foreach (var added in await ctx.Services.GetRequiredService<IRepository<OutboxMessage, Guid>>().AddRangeAsync([message], ctx.CancellationToken))
                {
                    added.ThrowIfFailure();
                }
            })).ThrowIfFailure();
        }

        clock.Now = _origin.AddMilliseconds(vector.NowMs);
        var options = new OutboxOptions();
        var probe = new OutboxBacklogProbe(new OutboxDatabases(host.Services, options, clock), options, clock, NullLogger.Instance);
        await probe.ProbeAsync(CancellationToken.None);
        return Assert.IsType<OutboxBacklog>(probe.Backlog);
    }

    /// <summary>
    /// 向量里的毫秒数换成时刻
    /// </summary>
    private static DateTimeOffset? At(long? ms) => ms is { } value ? _origin.AddMilliseconds(value) : null;

    /// <summary>
    /// 可以拨到任意时刻（含往回拨）的时钟
    /// </summary>
    private sealed class SettableClock : TimeProvider
    {
        /// <summary>
        /// 此刻
        /// </summary>
        public DateTimeOffset Now { get; set; } = _origin;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>
    /// 向量文件的对象模型
    /// </summary>
    /// <param name="Cases">用例</param>
    private sealed record BacklogVectors(BacklogCase[] Cases);

    /// <summary>
    /// 一个用例
    /// </summary>
    /// <param name="Name">名字</param>
    /// <param name="NowMs">此刻（毫秒）</param>
    /// <param name="Rows">发件箱的行</param>
    /// <param name="Pending">该投递的未投递行数</param>
    /// <param name="OldestPendingMs">最老一条的等待时间（毫秒）；没有为空</param>
    /// <param name="DeadLettered">死信行数</param>
    private sealed record BacklogCase(string Name, long NowMs, BacklogRow[] Rows, long Pending, long? OldestPendingMs, long DeadLettered);

    /// <summary>
    /// 发件箱的一行
    /// </summary>
    /// <param name="CreatedAtMs">创建时间（毫秒）</param>
    /// <param name="NotBeforeMs">开始该投递的时刻（毫秒）；立即发布的行为空</param>
    /// <param name="NextAttemptAtMs">下一次投递时间（毫秒）；旧行为空</param>
    /// <param name="Attempts">已尝试次数</param>
    /// <param name="Dispatched">是否已投递</param>
    /// <param name="DeadLettered">是否已进死信</param>
    private sealed record BacklogRow(long CreatedAtMs, long? NotBeforeMs, long? NextAttemptAtMs, int Attempts, bool Dispatched, bool DeadLettered);
}
