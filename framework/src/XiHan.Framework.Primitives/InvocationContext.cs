// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Primitives;

/// <summary>
/// 一次调用在管道内的上下文
/// </summary>
/// <remarks>
/// 不绑定 HTTP；跨进程传播的字段与载体由 RFC-0003 定义
/// </remarks>
[ApiLevelAttribute(Stability.Stable, "5.0")]
public sealed partial class InvocationContext
{
    /// <summary>
    /// 调用作用域内的对象袋
    /// </summary>
    /// <remarks>
    /// 派生上下文与源上下文共享同一个实例；并发字典：并行的分支经各自的派生上下文同时写入时不会弄坏它（ADR-0138）
    /// </remarks>
    private readonly ConcurrentDictionary<object, object?> _items;

    /// <summary>
    /// 创建上下文
    /// </summary>
    public InvocationContext()
    {
        _items = new ConcurrentDictionary<object, object?>();
    }

    /// <summary>
    /// 从已有上下文派生
    /// </summary>
    /// <remarks>
    /// 复制截止时间、Trace 与服务提供器，替换 Baggage 与取消令牌，并共享 <see cref="Items"/>
    /// </remarks>
    /// <param name="source">源上下文</param>
    /// <param name="baggage">派生上下文的 Baggage，调用方已校验</param>
    /// <param name="cancellationToken">派生上下文的取消令牌</param>
    [SetsRequiredMembers]
    private InvocationContext(InvocationContext source, IReadOnlyDictionary<string, string> baggage, CancellationToken cancellationToken)
    {
        // 直接引用源字典而非复制：中间件在派生上下文上写入的 Items 必须对上游可见（例如调用结果槽）
        _items = source._items;
        CancellationToken = cancellationToken;
        Deadline = source.Deadline;
        TraceId = source.TraceId;
        SpanId = source.SpanId;
        TraceFlags = source.TraceFlags;
        Baggage = baggage;
        Services = source.Services;
    }

    /// <summary>
    /// 取消令牌
    /// </summary>
    /// <remarks>
    /// 到达 <see cref="Deadline"/> 时必须触发
    /// </remarks>
    public required CancellationToken CancellationToken { get; init; }

    /// <summary>
    /// 绝对截止时间（UTC）
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 表示无截止。下游调用的截止时间不得晚于上游
    /// </remarks>
    public DateTimeOffset? Deadline { get; init; }

    /// <summary>
    /// W3C Trace Context 的 trace-id：32 位小写十六进制
    /// </summary>
    public required string TraceId
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = TraceIdPattern().IsMatch(value)
                ? value
                : throw new ArgumentException("TraceId must be 32 lowercase hexadecimal characters.", nameof(value));
        }
    }

    /// <summary>
    /// W3C Trace Context 的 parent-id：16 位小写十六进制
    /// </summary>
    public required string SpanId
    {
        get => field;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = SpanIdPattern().IsMatch(value)
                ? value
                : throw new ArgumentException("SpanId must be 16 lowercase hexadecimal characters.", nameof(value));
        }
    }

    /// <summary>
    /// W3C Trace Context 的 trace-flags
    /// </summary>
    /// <remarks>
    /// 上游（载体的 <c>traceparent</c>、宿主当前的 Activity）给出的标志，采样位为 <see cref="ActivityTraceFlags.Recorded"/>；上游「不采样」原样保留。为 <see langword="null"/> 时没有上游，trace-id 由内核生成，这次调用是链路的根，Observe 阶段按根 Span 交给采样器（RFC-0003 规则 7）
    /// </remarks>
    public ActivityTraceFlags? TraceFlags { get; init; }

    /// <summary>
    /// 随调用传播的键值
    /// </summary>
    /// <remarks>
    /// 键必须符合 <see cref="BaggageKeys.IsWellFormed"/>
    /// </remarks>
    public required IReadOnlyDictionary<string, string> Baggage
    {
        get => field;
        init => field = ValidateBaggage(value);
    }

    /// <summary>
    /// 调用作用域内的对象袋
    /// </summary>
    /// <remarks>
    /// 不跨进程传播。由 <see cref="WithBaggage"/> 与 <see cref="WithCancellation"/> 派生的上下文共享同一个袋，可以并发读写
    /// </remarks>
    public IDictionary<object, object?> Items => _items;

    /// <summary>
    /// 调用作用域的服务提供器
    /// </summary>
    /// <remarks>
    /// 不跨进程传播
    /// </remarks>
    public required IServiceProvider Services { get; init; }

    /// <summary>
    /// 读取 Baggage
    /// </summary>
    /// <param name="key">Baggage 键</param>
    /// <param name="value">键的值；没有该键时为 <see langword="null"/></param>
    /// <returns>有该键时为真</returns>
    public bool TryGetBaggage(string key, [MaybeNullWhen(false)] out string value)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Baggage.TryGetValue(key, out value);
    }

    /// <summary>
    /// 派生一个新增或覆盖了一项 Baggage 的上下文
    /// </summary>
    /// <remarks>
    /// 其余字段与 <see cref="Items"/> 共享。已登记的键（幂等键除外）的值必须通过 <see cref="BaggageKeys.IsAcceptableValue"/>，否则抛出 <see cref="ArgumentException"/>：程序内派生给出不合法的值是编程错误；外部输入要先按 <c>conventions/baggage-keys.md</c> 丢弃不合的成员再派生（ADR-0235）
    /// </remarks>
    /// <param name="key">Baggage 键，格式为 <c>xihan.&lt;name&gt;</c></param>
    /// <param name="value">键的值</param>
    /// <returns>新的上下文，源上下文不变</returns>
    public InvocationContext WithBaggage(string key, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!BaggageKeys.IsWellFormed(key))
        {
            throw new ArgumentException($"Baggage key '{key}' does not match the 'xihan.<name>' format.", nameof(key));
        }

        // 值约束只管已登记的键，未登记的键不出进程；幂等键不合法时由 Idempotency 阶段以校验错误拒绝，丢掉它会让重复调用执行两次（ADR-0204）
        if (BaggageKeys.IsRegistered(key) && key != BaggageKeys.IdempotencyKey && !BaggageKeys.IsAcceptableValue(value))
        {
            throw new ArgumentException($"The value of Baggage key '{key}' is empty, longer than {BaggageKeys.MaxValueLength} UTF-16 code units or contains control characters or lone surrogates.", nameof(value));
        }

        // Baggage 不可变：复制一份再写入，源上下文看不到新键
        var copy = new Dictionary<string, string>(Baggage, StringComparer.Ordinal)
        {
            [key] = value,
        };
        return new InvocationContext(this, copy, CancellationToken);
    }

    /// <summary>
    /// 派生一个使用另一个取消令牌的上下文（例如把截止时间落为取消）
    /// </summary>
    /// <remarks>
    /// 其余字段与 <see cref="Items"/> 共享
    /// </remarks>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>新的上下文，源上下文不变</returns>
    public InvocationContext WithCancellation(CancellationToken cancellationToken) => new(this, Baggage, cancellationToken);

    /// <summary>
    /// 在 <paramref name="now"/> 时刻是否已超过截止时间
    /// </summary>
    /// <param name="now">当前时刻</param>
    /// <returns>已到或超过截止时间时为真；没有截止时间时为假</returns>
    public bool IsExpired(DateTimeOffset now) => Deadline is { } deadline && now >= deadline;

    /// <summary>
    /// 在 <paramref name="now"/> 时刻距截止时间的剩余时长
    /// </summary>
    /// <remarks>
    /// 无截止时为 <see langword="null"/>，已超时为零
    /// </remarks>
    /// <param name="now">当前时刻</param>
    /// <returns>剩余时长</returns>
    public TimeSpan? RemainingTime(DateTimeOffset now)
    {
        // 没有截止时间，等多久都可以
        if (Deadline is not { } deadline)
        {
            return null;
        }

        // 已超时统一收敛为零而不是负数，便于调用方直接作为超时时长使用
        var remaining = deadline - now;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>
    /// 校验 Baggage 的每个键都符合 <c>xihan.&lt;name&gt;</c> 格式
    /// </summary>
    /// <remarks>
    /// 通过时返回一份只读副本：校验之后调用方再改原字典，既不能绕过键格式校验，也改不到已经建好的上下文（ADR-0138）
    /// </remarks>
    /// <param name="baggage">建上下文时给出的键值</param>
    /// <returns>只读副本</returns>
    private static FrozenDictionary<string, string> ValidateBaggage(IReadOnlyDictionary<string, string> baggage)
    {
        ArgumentNullException.ThrowIfNull(baggage);
        // 有一个键不合格式就整体拒绝
        foreach (var key in baggage.Keys)
        {
            if (!BaggageKeys.IsWellFormed(key))
            {
                throw new ArgumentException($"Baggage key '{key}' does not match the 'xihan.<name>' format.", nameof(baggage));
            }
        }

        return baggage.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>
    /// trace-id 格式的正则：32 位小写十六进制
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[0-9a-f]{32}\\z")]
    private static partial Regex TraceIdPattern();

    /// <summary>
    /// parent-id 格式的正则：16 位小写十六进制
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[0-9a-f]{16}\\z")]
    private static partial Regex SpanIdPattern();
}
