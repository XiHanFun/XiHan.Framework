// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using StackExchange.Redis;
using XiHan.Framework.Messaging.Abstractions;

namespace XiHan.Framework.Messaging.Redis;

/// <summary>
/// 判断客户端抛出的异常算不算代理不可用
/// </summary>
internal static class RedisFailures
{
    /// <summary>
    /// 是不是 Redis 这一侧的失败，要按 <see cref="MessagingErrors.BrokerUnavailable"/> 处理
    /// </summary>
    /// <remarks>
    /// 连接断开与服务端报错是 <see cref="RedisException"/>，超时是 <see cref="TimeoutException"/>；命令发不到所连的节点（主从切换后它成了只读副本等）是 <see cref="RedisCommandException"/>，它直接继承 <see cref="Exception"/>，要单独列出。参数错误等编程错误不算，原样抛给调用方
    /// </remarks>
    /// <param name="exception">客户端抛出的异常</param>
    /// <returns>是 Redis 这一侧的失败为真</returns>
    public static bool IsUnavailable(Exception exception) => exception is RedisException or RedisCommandException or TimeoutException;
}
