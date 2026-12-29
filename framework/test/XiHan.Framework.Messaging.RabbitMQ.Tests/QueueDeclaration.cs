// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Messaging.RabbitMQ.Tests;

/// <summary>
/// 打桩通道记下的一次队列声明
/// </summary>
/// <param name="Name">队列名</param>
/// <param name="Durable">是否持久</param>
/// <param name="Exclusive">是否独占（随连接删除）</param>
/// <param name="AutoDelete">最后一个消费者离开后是否自动删除</param>
public sealed record QueueDeclaration(string Name, bool Durable, bool Exclusive, bool AutoDelete)
{
    /// <summary>
    /// 声明时带的参数
    /// </summary>
    /// <remarks>
    /// 没有参数为空；只看 TTL 与死信的用例读它
    /// </remarks>
    public IReadOnlyDictionary<string, object?>? Arguments { get; init; }
}
