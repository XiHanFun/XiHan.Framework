// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using StackExchange.Redis;

namespace XiHan.Framework.Caching.Redis.Tests;

/// <summary>
/// 按脚本交出几页键的 Redis 连接
/// </summary>
/// <remarks>
/// 以 <see cref="DispatchProxy"/> 生成，同一个替身同时充当连接、数据库与订阅端，只实现按前缀删除用到的成员：<c>SCAN</c> 依次交出 <see cref="Pages"/>，<c>KeyDeleteAsync</c> 记下删掉的键，<c>Publish</c> 记下发往频道的内容，<c>Subscribe</c> 不做事。其余成员抛 <see cref="NotSupportedException"/>
/// </remarks>
public class FakeScanConnection : DispatchProxy
{
    /// <summary>
    /// 每页的取法：交回这一页的键，或抛出异常
    /// </summary>
    public List<Func<string[]>> Pages { get; } = [];

    /// <summary>
    /// 已经删掉的键，按删除次序
    /// </summary>
    public List<string> Deleted { get; } = [];

    /// <summary>
    /// 发往变更频道的内容
    /// </summary>
    public List<string> Published { get; } = [];

    /// <summary>
    /// 写入键时给的过期参数，按写入次序
    /// </summary>
    public List<string?> Expiries { get; } = [];

    /// <summary>
    /// 排在前面的几次频道订阅各自抛出的异常，抛完才订阅成功
    /// </summary>
    public Queue<Exception> SubscribeFailures { get; } = [];

    /// <summary>
    /// 排在前面的几次发布各自抛出的异常，抛完才发布成功
    /// </summary>
    public Queue<Exception> PublishFailures { get; } = [];

    /// <summary>
    /// 创建一个替身连接
    /// </summary>
    /// <returns>交给存储的连接，与用来设定页面、查看结果的替身</returns>
    public static (IConnectionMultiplexer Connection, FakeScanConnection Fake) Create()
    {
        var connection = Create<IConnectionMultiplexer, FakeScanConnection>();
        return (connection, (FakeScanConnection)(object)connection);
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case nameof(IConnectionMultiplexer.GetDatabase):
                return Forward<IDatabase>();
            case nameof(IConnectionMultiplexer.GetSubscriber):
                return Forward<ISubscriber>();
            case nameof(IDatabase.ExecuteAsync):
                return ScanAsync((object[])args![1]!);
            case nameof(IDatabase.KeyDeleteAsync):
                var keys = (RedisKey[])args![0]!;
                Deleted.AddRange(keys.Select(static key => (string)key!));
                return Task.FromResult((long)keys.Length);
            case nameof(ISubscriber.Publish) when PublishFailures.TryDequeue(out var refused):
                throw refused;
            case nameof(ISubscriber.Publish):
                Published.Add(((RedisValue)args![1]!).ToString());
                return 0L;
            case nameof(ISubscriber.Subscribe):
                return SubscribeFailures.TryDequeue(out var failure) ? throw failure : null;
            case nameof(IDatabase.StringSetAsync):
                Expiries.Add(args![2]?.ToString());
                return Task.FromResult(true);
            default:
                throw new NotSupportedException($"The fake connection does not implement '{targetMethod.Name}'.");
        }
    }

    /// <summary>
    /// 另一个接口上的替身，调用都转到这一个
    /// </summary>
    /// <typeparam name="T">要实现的接口</typeparam>
    /// <returns>替身</returns>
    private T Forward<T>()
        where T : class
    {
        var proxy = Create<T, Forwarder>();
        ((Forwarder)(object)proxy).Owner = this;
        return proxy;
    }

    /// <summary>
    /// 交出游标指着的那一页
    /// </summary>
    /// <param name="arguments">SCAN 的参数，第一个是游标，取作页的下标</param>
    /// <returns>下一个游标与这一页的键；这一页设定为抛出时是失败的任务</returns>
    private async Task<RedisResult> ScanAsync(object[] arguments)
    {
        await Task.Yield();
        var page = int.Parse((string)arguments[0], System.Globalization.CultureInfo.InvariantCulture);
        var keys = Pages[page]();
        var next = page + 1 < Pages.Count ? page + 1 : 0;
        return RedisResult.Create(
        [
            RedisResult.Create((RedisValue)next.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            RedisResult.Create([.. keys.Select(static key => (RedisValue)key)]),
        ]);
    }

    /// <summary>
    /// 把调用转给替身连接
    /// </summary>
    public class Forwarder : DispatchProxy
    {
        /// <summary>
        /// 真正处理调用的替身
        /// </summary>
        public FakeScanConnection? Owner { get; set; }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Owner!.Invoke(targetMethod, args);
    }
}
