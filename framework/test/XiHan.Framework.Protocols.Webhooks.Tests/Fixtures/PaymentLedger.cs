// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Concurrent;

namespace XiHan.Framework.Protocols.Webhooks.Tests.Fixtures;

/// <summary>
/// 记下确认支付操作的每次调用
/// </summary>
/// <remarks>
/// 单例；按订单号幂等：同一订单再确认只加次数，不重复入账
/// </remarks>
internal sealed class PaymentLedger
{
    /// <summary>
    /// 每次调用，按发生的先后
    /// </summary>
    public ConcurrentQueue<PaymentCall> Calls { get; } = new();

    /// <summary>
    /// 订单号到确认次数
    /// </summary>
    public ConcurrentDictionary<string, int> Confirmed { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// 记一次确认，返回这个订单的确认次数
    /// </summary>
    public int Confirm(PaymentCall call)
    {
        Calls.Enqueue(call);
        return Confirmed.AddOrUpdate(call.Order, 1, static (_, times) => times + 1);
    }

    /// <summary>
    /// 等到调用数达到 <paramref name="count"/>
    /// </summary>
    /// <remarks>
    /// 后台处理的用例用它；最多等 10 秒
    /// </remarks>
    public async Task WaitForCallsAsync(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (Calls.Count < count && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.True(Calls.Count >= count, $"Expected {count} calls but saw {Calls.Count}.");
    }
}
