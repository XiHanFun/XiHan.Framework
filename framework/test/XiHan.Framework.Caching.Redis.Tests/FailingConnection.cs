// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using StackExchange.Redis;

namespace XiHan.Framework.Caching.Redis.Tests;

/// <summary>
/// 每条命令都以同一个异常失败的 Redis 连接
/// </summary>
/// <remarks>
/// 以 <see cref="DispatchProxy"/> 生成，同一个替身类型同时充当连接、数据库与批次：取数据库与批次照常返回，批次的 <c>Execute</c> 不做事，返回任务的命令交回失败的任务，同步的命令直接抛出
/// </remarks>
public class FailingConnection : DispatchProxy
{
    /// <summary>
    /// 每条命令的失败原因
    /// </summary>
    private Exception _failure = new InvalidOperationException("The failure has not been set.");

    /// <summary>
    /// 创建一个替身连接
    /// </summary>
    /// <param name="failure">每条命令的失败原因</param>
    /// <returns>交给存储的连接</returns>
    public static IConnectionMultiplexer Create(Exception failure) => (IConnectionMultiplexer)Create(typeof(IConnectionMultiplexer), failure);

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var returns = targetMethod!.ReturnType;
        // 取数据库与批次不发命令，照常返回
        if (returns == typeof(IDatabase) || returns == typeof(IBatch))
        {
            return Create(returns, _failure);
        }

        // 批次只是把命令发出去，失败体现在各条命令的任务上
        if (returns == typeof(void))
        {
            return null;
        }

        // 异步命令：失败放在任务里；同步命令：直接抛出
        return returns.IsGenericType && returns.GetGenericTypeDefinition() == typeof(Task<>)
            ? typeof(Task).GetMethods().Single(static method => method is { Name: nameof(Task.FromException), IsGenericMethod: true })
                .MakeGenericMethod(returns.GenericTypeArguments).Invoke(null, [_failure])
            : throw _failure;
    }

    /// <summary>
    /// 创建实现给定接口的替身
    /// </summary>
    /// <param name="contract">要实现的接口</param>
    /// <param name="failure">每条命令的失败原因</param>
    /// <returns>替身</returns>
    private static object Create(Type contract, Exception failure)
    {
        var proxy = Create(contract, typeof(FailingConnection));
        ((FailingConnection)proxy)._failure = failure;
        return proxy;
    }
}
