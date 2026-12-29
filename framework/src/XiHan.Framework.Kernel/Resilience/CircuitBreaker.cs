// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Kernel.Resilience;

/// <summary>
/// 简单熔断器
/// </summary>
/// <remarks>
/// 连续失败达到阈值即打开，打开期间拒绝调用；到期进入半开放一次试探，试探成功关闭、失败重新打开。每次放行给一个轮次，状态一变轮次就变：结束时轮次对不上的调用是状态改变之前放行的，它的结论不再影响现在的状态。状态转移在锁内完成；时间来自 <see cref="TimeProvider"/>，便于测试推进
/// </remarks>
internal sealed class CircuitBreaker
{
    /// <summary>
    /// 连续失败阈值
    /// </summary>
    private readonly int _failureThreshold;

    /// <summary>
    /// 打开持续时长
    /// </summary>
    private readonly TimeSpan _breakDuration;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 保护状态的锁
    /// </summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 当前状态
    /// </summary>
    private CircuitState _state = CircuitState.Closed;

    /// <summary>
    /// 连续失败次数（关闭态计数）
    /// </summary>
    private int _failures;

    /// <summary>
    /// 打开态到期时刻
    /// </summary>
    private DateTimeOffset _openUntil;

    /// <summary>
    /// 半开态是否已放出试探调用
    /// </summary>
    private bool _probing;

    /// <summary>
    /// 当前轮次，每次状态转移加一
    /// </summary>
    private long _round;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="failureThreshold">关闭态下连续失败多少次后打开，至少为 1</param>
    /// <param name="breakDuration">打开后持续多久才允许试探，必须为正</param>
    /// <param name="clock">时钟</param>
    public CircuitBreaker(int failureThreshold, TimeSpan breakDuration, TimeProvider clock)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failureThreshold, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(breakDuration, TimeSpan.Zero);
        _failureThreshold = failureThreshold;
        _breakDuration = breakDuration;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>
    /// 当前状态
    /// </summary>
    public CircuitState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>
    /// 尝试进入
    /// </summary>
    /// <remarks>
    /// 关闭态放行；打开态未到期拒绝并给出剩余时长，到期转半开放出一次试探；半开态已有试探在途时拒绝
    /// </remarks>
    /// <param name="round">放行时的轮次，结束时交回；拒绝时没有意义</param>
    /// <param name="retryAfter">拒绝时建议的等待时长，放行时为零</param>
    /// <returns>放行为真，之后必须以成功、失败或放弃之一结束；拒绝为假</returns>
    public bool TryEnter(out long round, out TimeSpan retryAfter)
    {
        // 判断与状态转移在锁内完成，到期时只有一个调用能拿到试探名额
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            round = _round;
            switch (_state)
            {
                // 关闭：正常放行
                case CircuitState.Closed:
                    retryAfter = TimeSpan.Zero;
                    return true;
                // 打开且没到期：拒绝，并告诉调用方还要等多久
                case CircuitState.Open when now < _openUntil:
                    retryAfter = _openUntil - now;
                    return false;
                case CircuitState.Open:
                    // 到期：半开，只放一次试探，其余仍拒绝，直到试探给出结论
                    round = MoveTo(CircuitState.HalfOpen);
                    _probing = true;
                    retryAfter = TimeSpan.Zero;
                    return true;
                default:
                    // 半开：已有试探在途就拒绝，否则这一个成为新的试探
                    if (_probing)
                    {
                        retryAfter = _breakDuration;
                        return false;
                    }

                    _probing = true;
                    retryAfter = TimeSpan.Zero;
                    return true;
            }
        }
    }

    /// <summary>
    /// 放弃一次已放行但没有得出结论的进入
    /// </summary>
    /// <remarks>
    /// 随后被限流或并发拒绝、排队被取消，或执行途中调用方取消。半开态让出试探名额给下一个调用
    /// </remarks>
    /// <param name="round">放行时给的轮次</param>
    public void Abandon(long round)
    {
        // 状态与试探名额在锁内一起判断
        lock (_gate)
        {
            // 只有这一轮的试探才有名额要让出；关闭与打开态、更早放行的调用都不变
            if (_state == CircuitState.HalfOpen && round == _round)
            {
                _probing = false;
            }
        }
    }

    /// <summary>
    /// 记一次成功
    /// </summary>
    /// <remarks>
    /// 清零连续失败；半开态试探成功即关闭；放行之后状态变过的不计
    /// </remarks>
    /// <param name="round">放行时给的轮次</param>
    public void RecordSuccess(long round)
    {
        // 清零计数与状态转移在锁内一起完成
        lock (_gate)
        {
            // 放行之后状态变过：它说的是更早的情况，不能替现在的试探下结论
            if (round != _round)
            {
                return;
            }

            _failures = 0;
            // 半开到关闭：试探成功，说明下游已恢复
            if (_state == CircuitState.HalfOpen)
            {
                MoveTo(CircuitState.Closed);
                _probing = false;
            }
        }
    }

    /// <summary>
    /// 记一次失败
    /// </summary>
    /// <remarks>
    /// 关闭态计数达到阈值即打开；半开态试探失败重新打开；放行之后状态变过的不计
    /// </remarks>
    /// <param name="round">放行时给的轮次</param>
    public void RecordFailure(long round)
    {
        // 计数与状态转移在锁内一起完成，并发失败不会漏计
        lock (_gate)
        {
            // 放行之后状态变过：不计，免得打开前的慢调用把刚放出的试探作废
            if (round != _round)
            {
                return;
            }

            // 半开态试探失败立即重新打开；关闭态累计到阈值才打开
            switch (_state)
            {
                case CircuitState.HalfOpen:
                    Open();
                    break;
                case CircuitState.Closed when ++_failures >= _failureThreshold:
                    Open();
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>
    /// 打开：记到期时刻、清零计数
    /// </summary>
    private void Open()
    {
        MoveTo(CircuitState.Open);
        _openUntil = _clock.GetUtcNow() + _breakDuration;
        _failures = 0;
        _probing = false;
    }

    /// <summary>
    /// 转到另一个状态并开始新的一轮
    /// </summary>
    /// <param name="state">新状态</param>
    /// <returns>新的轮次</returns>
    private long MoveTo(CircuitState state)
    {
        _state = state;
        return ++_round;
    }
}
