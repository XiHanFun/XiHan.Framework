// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using StackExchange.Redis;

namespace XiHan.Framework.Messaging.Redis.Tests;

/// <summary>
/// 打桩的 <see cref="IConnectionMultiplexer"/>：始终已连接，数据库是给定的那一个
/// </summary>
/// <remarks>
/// 以 <see cref="DispatchProxy"/> 生成，只实现代理用到的成员；关闭与释放不做事。其余成员抛 <see cref="NotSupportedException"/>
/// </remarks>
public class FakeRedisConnection : DispatchProxy
{
    /// <summary>
    /// 连接交出的数据库
    /// </summary>
    private IDatabase? _database;

    /// <summary>
    /// 创建一个打桩连接
    /// </summary>
    /// <param name="database">连接交出的数据库</param>
    /// <returns>交给代理的连接</returns>
    public static IConnectionMultiplexer Create(IDatabase database)
    {
        var connection = Create<IConnectionMultiplexer, FakeRedisConnection>();
        ((FakeRedisConnection)(object)connection)._database = database;
        return connection;
    }

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod!.Name switch
    {
        "get_IsConnected" => true,
        nameof(IConnectionMultiplexer.GetDatabase) => _database,
        nameof(IConnectionMultiplexer.CloseAsync) => Task.CompletedTask,
        nameof(IDisposable.Dispose) => null,
        _ => throw new NotSupportedException($"The fake connection does not support {targetMethod.Name}."),
    };
}
