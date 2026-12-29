// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Messaging.Conformance;

/// <summary>
/// 记下每次排期的延迟投递代理，供发件箱套件使用
/// </summary>
/// <remarks>
/// 逐项成功；发件箱套件用它核对没有活动工作单元时排期直接交给 Provider、有时不交给它（ADR-0366）。套件串行调用，记录不加锁
/// </remarks>
internal sealed class RecordingDelayedBroker : IDelayedMessageBroker
{
    /// <summary>
    /// 调用记录
    /// </summary>
    private readonly List<(string Topic, IReadOnlyList<ScheduledMessage> Messages)> _calls = [];

    /// <summary>
    /// 每次批量排期的主题与消息，按调用顺序
    /// </summary>
    public IReadOnlyList<(string Topic, IReadOnlyList<ScheduledMessage> Messages)> Calls => [.. _calls];

    /// <inheritdoc />
    public async ValueTask<Result> ScheduleAsync(string topic, ScheduledMessage message, CancellationToken cancellationToken)
        => (await ScheduleManyAsync(topic, [message], cancellationToken).ConfigureAwait(false))[0];

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<Result>> ScheduleManyAsync(string topic, IReadOnlyList<ScheduledMessage> messages, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        _calls.Add((topic, [.. messages]));
        return ValueTask.FromResult<IReadOnlyList<Result>>([.. messages.Select(static _ => Result.Success())]);
    }
}
