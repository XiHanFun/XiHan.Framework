// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Messaging.Conformance;

namespace XiHan.Framework.Messaging.InMemory.Tests;

/// <summary>
/// 延迟投递一致性套件跑在内存实现上
/// </summary>
/// <remarks>
/// 判定到期只看宿主时钟，另跑推进与回拨宿主时钟的用例；容量用例把排期的上限配成 4；同时到期的条数多于一次交给代理的 1000 条（ADR-0366）
/// </remarks>
public sealed class InMemoryMessageSchedulerConformanceTests : MessageSchedulerConformance
{
    /// <inheritdoc />
    protected override bool UsesHostClock => true;

    /// <inheritdoc />
    protected override int? Capacity => 4;

    /// <inheritdoc />
    protected override int BurstSize => InMemoryMessageScheduler.PublishBatchSize + 500;

    /// <inheritdoc />
    protected override IEnumerable<KeyValuePair<string, string?>> CapacityConfiguration => [new($"{InMemoryMessagingOptions.ConfigurationSection}:MaxScheduledMessages", "4")];

    /// <inheritdoc />
    protected override IFeature CreateFeature() => new InMemoryMessagingFeature();
}
