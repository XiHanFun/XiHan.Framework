// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Abstractions.Remote;

/// <summary>
/// 远程配置源的选项
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed record RemoteConfigurationOptions
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <remarks>
    /// 命名空间只有空白或有孤立的代理项时抛出 <see cref="ArgumentException"/>：Provider 把它编进请求（Nacos 的 <c>dataId</c> 经百分号编码），只差在孤立代理项上的两个命名空间取的是同一份文档（ADR-0321）
    /// </remarks>
    /// <param name="namespace">远程配置的命名空间，决定取哪一份文档</param>
    public RemoteConfigurationOptions(string @namespace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(@namespace);
        Namespace = !UnicodeText.HasLoneSurrogate(@namespace) ? @namespace : throw new ArgumentException("The remote configuration namespace must not contain lone surrogates.", nameof(@namespace));
    }

    /// <summary>
    /// 命名空间
    /// </summary>
    public string Namespace { get; }

    /// <summary>
    /// 把文档挂到的配置节（如 <c>Remote</c>），为空时挂在根
    /// </summary>
    public string? Prefix { get; init; }

    /// <summary>
    /// 轮询周期
    /// </summary>
    /// <remarks>
    /// 默认 30 秒，<see langword="null"/> 关闭轮询
    /// </remarks>
    public TimeSpan? PollInterval
    {
        get => field;
        init => field = value is null || value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The poll interval must be positive.");
    } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 轮询计时用的时钟
    /// </summary>
    /// <remarks>
    /// 默认系统时钟；测试换成可推进的时钟，轮询由用例触发而不是等真实时间
    /// </remarks>
    public TimeProvider Clock
    {
        get => field;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    } = TimeProvider.System;

    /// <summary>
    /// 构建配置时首次加载的超时
    /// </summary>
    /// <remarks>
    /// 默认 10 秒。到期时客户端抛出取消或按契约返回无值，都按 <see cref="ConfigurationErrors.RemoteUnavailable"/>（<c>reason</c> 为 <c>load timeout</c>）处理；客户端自己有多个地址时，各地址的尝试共用这一个时限
    /// </remarks>
    public TimeSpan LoadTimeout
    {
        get => field;
        init => field = value > TimeSpan.Zero ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The load timeout must be positive.");
    } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 首次加载失败时是否继续（为空）
    /// </summary>
    /// <remarks>
    /// 默认 <see langword="false"/>：抛出让启动失败。失败包括客户端返回失败、超时与客户端抛出异常。为 <see langword="true"/> 时该源为空，<see cref="PollInterval"/> 非空时照常轮询，第一次成功即装入
    /// </remarks>
    public bool Optional { get; init; }

    /// <summary>
    /// 加载或轮询失败时的回调（配置在日志之前构建，这里是唯一的报告渠道）
    /// </summary>
    /// <remarks>
    /// 回调自己抛出的异常被丢弃：不改变首次加载按 <see cref="Optional"/> 得出的结果，也不终止轮询
    /// </remarks>
    public Action<Error>? OnError { get; init; }
}
