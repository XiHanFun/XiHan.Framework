// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using Confluent.Kafka;

namespace XiHan.Framework.Messaging.Kafka.Tests;

/// <summary>
/// 打桩的延迟主题消费者：一个分区上预置的消息，记录暂停、恢复、回退与提交
/// </summary>
/// <remarks>
/// 以 <see cref="DispatchProxy"/> 生成，只实现转发循环用到的成员：<c>Subscribe(string)</c> 记下订阅的正则；<c>Consume(TimeSpan)</c> 分区没暂停时按读位置交出下一条，暂停或读完时至多等 20 毫秒后交回空；<c>Pause</c> / <c>Resume</c> 切换暂停；<c>Seek</c> 改读位置；<c>Commit(ConsumeResult)</c> 记下位点。其余成员抛 <see cref="NotSupportedException"/>
/// </remarks>
public class FakeDelayConsumer : DispatchProxy
{
    /// <summary>
    /// 保护读位置与记录的锁
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 预置的消息，下标即位点
    /// </summary>
    private readonly List<(string Topic, Message<string?, byte[]> Message)> _records = [];

    /// <summary>
    /// 下一次读的位点
    /// </summary>
    private int _position;

    /// <summary>
    /// 分区是否暂停
    /// </summary>
    private bool _paused;

    /// <summary>
    /// 订阅的正则
    /// </summary>
    public string? Pattern { get; private set; }

    /// <summary>
    /// 提交过的位点，按顺序
    /// </summary>
    public List<long> Committed { get; } = [];

    /// <summary>
    /// 暂停过的次数
    /// </summary>
    public int Pauses { get; private set; }

    /// <summary>
    /// 恢复过的次数
    /// </summary>
    public int Resumes { get; private set; }

    /// <summary>
    /// 创建一个预置了消息的打桩消费者
    /// </summary>
    public static (IConsumer<string?, byte[]> Consumer, FakeDelayConsumer Fake) Create(params (string Topic, Message<string?, byte[]> Message)[] records)
    {
        var consumer = DispatchProxy.Create<IConsumer<string?, byte[]>, FakeDelayConsumer>();
        var fake = (FakeDelayConsumer)(object)consumer;
        fake._records.AddRange(records);
        return (consumer, fake);
    }

    /// <summary>
    /// 在锁内读一份记录的快照
    /// </summary>
    public T Read<T>(Func<FakeDelayConsumer, T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        lock (_gate)
        {
            return read(this);
        }
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        ArgumentNullException.ThrowIfNull(targetMethod);
        args ??= [];
        switch (targetMethod.Name)
        {
            case "Subscribe" when args[0] is string pattern:
                Pattern = pattern;
                return null;
            case "Consume" when args[0] is TimeSpan timeout:
                return Consume(timeout);
            case "Pause":
                lock (_gate)
                {
                    _paused = true;
                    Pauses++;
                }

                return null;
            case "Resume":
                lock (_gate)
                {
                    _paused = false;
                    Resumes++;
                }

                return null;
            case "Seek" when args[0] is TopicPartitionOffset offset:
                lock (_gate)
                {
                    _position = (int)offset.Offset.Value;
                }

                return null;
            case "Commit" when args[0] is ConsumeResult<string?, byte[]> result:
                lock (_gate)
                {
                    Committed.Add(result.Offset.Value);
                }

                return null;
            case "Close":
            case "Dispose":
                return null;
            default:
                throw new NotSupportedException($"The fake delay consumer does not support {targetMethod.Name}.");
        }
    }

    /// <summary>
    /// 分区没暂停时交出下一条，否则稍等后交回空
    /// </summary>
    private ConsumeResult<string?, byte[]>? Consume(TimeSpan timeout)
    {
        lock (_gate)
        {
            if (!_paused && _position < _records.Count)
            {
                var offset = _position++;
                var (topic, message) = _records[offset];
                return new ConsumeResult<string?, byte[]> { TopicPartitionOffset = new TopicPartitionOffset(topic, new Partition(0), new Offset(offset)), Message = message };
            }
        }

        // 没有可交的：照真实消费者等一会儿再交回空，转发循环不会空转
        Thread.Sleep(timeout < TimeSpan.FromMilliseconds(20) ? timeout : TimeSpan.FromMilliseconds(20));
        return null;
    }
}
