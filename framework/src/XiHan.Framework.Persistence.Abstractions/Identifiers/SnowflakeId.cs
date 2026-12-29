// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Persistence.Abstractions.Identifiers;

/// <summary>
/// 雪花标识的位布局与解析结果（RFC-0005「标识生成」）
/// </summary>
/// <remarks>
/// 符号位恒为 0，其后 41 位是自 epoch 起的毫秒数、10 位机器位、12 位同一毫秒内的序列
/// 只能经 <see cref="Parse"/> 从值分解得到：值与各分量总是一致，不能单独构造出对不上的实例（ADR-0164）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public readonly record struct SnowflakeId
{
    /// <summary>
    /// 由分解出的各分量创建
    /// </summary>
    /// <param name="value">标识</param>
    /// <param name="timestamp">生成时刻（UTC）</param>
    /// <param name="workerId">机器位</param>
    /// <param name="sequence">同一毫秒内的序列</param>
    private SnowflakeId(long value, DateTimeOffset timestamp, int workerId, int sequence)
    {
        Value = value;
        Timestamp = timestamp;
        WorkerId = workerId;
        Sequence = sequence;
    }

    /// <summary>
    /// 64 位值
    /// </summary>
    public long Value { get; }

    /// <summary>
    /// 生成时刻（UTC）
    /// </summary>
    public DateTimeOffset Timestamp { get; }

    /// <summary>
    /// 工作节点 ID
    /// </summary>
    public int WorkerId { get; }

    /// <summary>
    /// 同一毫秒内的序号
    /// </summary>
    public int Sequence { get; }

    /// <summary>
    /// 时间戳位数
    /// </summary>
    public const int TimestampBits = 41;

    /// <summary>
    /// 机器位位数
    /// </summary>
    public const int WorkerIdBits = 10;

    /// <summary>
    /// 序列位数
    /// </summary>
    public const int SequenceBits = 12;

    /// <summary>
    /// 机器位的最大值（1023）
    /// </summary>
    public const int MaxWorkerId = (1 << WorkerIdBits) - 1;

    /// <summary>
    /// 序列的最大值（4095）：单个生成器每毫秒最多生成 4096 个标识
    /// </summary>
    public const int MaxSequence = (1 << SequenceBits) - 1;

    /// <summary>
    /// 时间戳的最大值（毫秒）：约 69.7 年
    /// </summary>
    public const long MaxTimestamp = (1L << TimestampBits) - 1;

    /// <summary>
    /// 机器位的起始位
    /// </summary>
    public const int WorkerIdShift = SequenceBits;

    /// <summary>
    /// 时间戳的起始位
    /// </summary>
    public const int TimestampShift = SequenceBits + WorkerIdBits;

    /// <summary>
    /// 按布局拼出标识
    /// </summary>
    /// <remarks>
    /// 任一段越界抛出 <see cref="ArgumentOutOfRangeException"/>
    /// </remarks>
    /// <param name="timestamp">自 epoch 起的毫秒数</param>
    /// <param name="workerId">机器位</param>
    /// <param name="sequence">序列</param>
    /// <returns>拼好的标识，非负</returns>
    public static long Compose(long timestamp, int workerId, int sequence)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timestamp);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(timestamp, MaxTimestamp);
        ArgumentOutOfRangeException.ThrowIfNegative(workerId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workerId, MaxWorkerId);
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sequence, MaxSequence);
        // 三段按位拼接：高位是毫秒数，中间是机器位，低位是序列
        return (timestamp << TimestampShift) | ((long)workerId << WorkerIdShift) | (long)sequence;
    }

    /// <summary>
    /// 按 <paramref name="epoch"/> 还原标识的时间戳、机器位与序列
    /// </summary>
    /// <remarks>
    /// 负数不是雪花标识，抛出 <see cref="ArgumentOutOfRangeException"/>
    /// </remarks>
    /// <param name="value">标识</param>
    /// <param name="epoch">生成它的生成器所用的 epoch</param>
    /// <returns>分解出的时间戳、机器位与序列</returns>
    public static SnowflakeId Parse(long value, DateTimeOffset epoch)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        // 右移去掉低位得到时间戳；机器位与序列用各自的最大值作掩码截出
        var timestamp = value >> TimestampShift;
        var workerId = (int)((value >> WorkerIdShift) & MaxWorkerId);
        var sequence = (int)(value & MaxSequence);
        return new SnowflakeId(value, epoch.ToUniversalTime().AddMilliseconds(timestamp), workerId, sequence);
    }
}
