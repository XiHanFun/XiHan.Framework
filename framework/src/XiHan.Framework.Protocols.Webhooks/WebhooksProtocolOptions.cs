// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks;

/// <summary>
/// 入站 Webhook 协议适配器选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Protocols:Webhooks</c> 显式读取：<c>StoreCapacity</c>、<c>DeferredCapacity</c>、<c>MaxReplayBatchSize</c>，都是正整数。请求体上限与处理方式由各接收方声明，不在这里
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WebhooksProtocolOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Protocols:Webhooks";

    /// <summary>
    /// 缺省内存存储的容量（条）
    /// </summary>
    /// <remarks>
    /// 默认 1000。满了淘汰最早写下的一条；应用替换了存储时不起作用
    /// </remarks>
    public int StoreCapacity
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The store capacity must be positive.");
    } = 1000;

    /// <summary>
    /// 先存后应答方式的后台队列容量（条）
    /// </summary>
    /// <remarks>
    /// 默认 1000。队列满时报文不被接受，处理结果为 <see cref="WebhooksErrors.DeferredFull"/>，按失败应答让发送方重试
    /// </remarks>
    public int DeferredCapacity
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The deferred queue capacity must be positive.");
    } = 1000;

    /// <summary>
    /// 一次重放的标识数上限
    /// </summary>
    /// <remarks>
    /// 默认 100。按去重后的标识数计，超过即整次调用 <see cref="WebhooksErrors.ReplayTooLarge"/>，一项也不处理
    /// </remarks>
    public int MaxReplayBatchSize
    {
        get => field;
        init => field = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The replay batch size limit must be positive.");
    } = 100;

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <remarks>
    /// 写了值（含空串）而不是不小于 1 的整数时抛出 <see cref="ArgumentException"/>，消息带完整的配置键；没写取缺省值
    /// </remarks>
    /// <param name="configuration">应用的根配置</param>
    /// <returns>配置覆盖后的选项；没写的用缺省值</returns>
    public static WebhooksProtocolOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        return new WebhooksProtocolOptions
        {
            StoreCapacity = ConfigurationValues.ReadInt32(section, "StoreCapacity", 1) ?? 1000,
            DeferredCapacity = ConfigurationValues.ReadInt32(section, "DeferredCapacity", 1) ?? 1000,
            MaxReplayBatchSize = ConfigurationValues.ReadInt32(section, "MaxReplayBatchSize", 1) ?? 100,
        };
    }
}
