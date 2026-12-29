// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Webhooks.Receivers;

/// <summary>
/// 接收方对一条验过的报文的派发决定
/// </summary>
/// <remarks>
/// <see cref="Invoke(string, ReadOnlyMemory{byte})"/>：以服务身份经完整管道调用一个操作，调用结果就是处理结果；<see cref="Ignore"/>：不调用任何操作，直接按成功处理（握手、心跳、不关心的事件）。<see cref="Tenant"/> 给出时以那个租户调用，没给时调用声明为平台调用（<c>spec/protocol/webhooks.md</c>「处理方式」）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed record WebhookDispatch
{
    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="operationId">操作 ID</param>
    /// <param name="payload">请求类型的 UTF-8 JSON；空表示 <c>{}</c></param>
    private WebhookDispatch(string? operationId, ReadOnlyMemory<byte> payload)
    {
        OperationId = operationId;
        Payload = payload;
    }

    /// <summary>
    /// 不调用任何操作
    /// </summary>
    public static WebhookDispatch Ignore { get; } = new(null, default);

    /// <summary>
    /// 要调用的操作 ID
    /// </summary>
    /// <remarks>
    /// <see cref="Ignore"/> 为 <see langword="null"/>
    /// </remarks>
    public string? OperationId { get; }

    /// <summary>
    /// 请求载荷（请求类型的 UTF-8 JSON）
    /// </summary>
    /// <remarks>
    /// 空表示 <c>{}</c>
    /// </remarks>
    public ReadOnlyMemory<byte> Payload { get; }

    /// <summary>
    /// 以哪个租户调用
    /// </summary>
    /// <remarks>
    /// 写进 Baggage 的 <c>xihan.tenant</c>，由 Tenant 阶段照常解析；<see langword="null"/> 时调用声明为平台调用（不问解析器、不补缺省租户）。给出时不能为空白
    /// </remarks>
    public string? Tenant
    {
        get => field;
        init => field = value is null || !string.IsNullOrWhiteSpace(value) ? value : throw new ArgumentException("The tenant must not be empty or whitespace; use null for a platform call.", nameof(value));
    }

    /// <summary>
    /// 关联的业务键
    /// </summary>
    /// <remarks>
    /// 如支付单号；回写进存储的处理结果，供报文管理按业务查找
    /// </remarks>
    public string? BusinessKey { get; init; }

    /// <summary>
    /// 以 JSON 载荷调用一个操作
    /// </summary>
    /// <param name="operationId">符合操作 ID 文法的操作 ID</param>
    /// <param name="payload">请求类型的 UTF-8 JSON；空表示 <c>{}</c></param>
    /// <returns>调用该操作的派发决定，可继续补上租户与业务键</returns>
    /// <exception cref="ArgumentException"><paramref name="operationId"/> 不合文法</exception>
    public static WebhookDispatch Invoke(string operationId, ReadOnlyMemory<byte> payload)
        => new(Primitives.OperationId.Validate(operationId), payload);

    /// <summary>
    /// 以类型化的请求调用一个操作
    /// </summary>
    /// <remarks>
    /// 请求按 <paramref name="typeInfo"/> 序列化成 UTF-8 JSON（源生成，不经反射）
    /// </remarks>
    /// <typeparam name="TRequest">操作的请求类型</typeparam>
    /// <param name="operationId">符合操作 ID 文法的操作 ID</param>
    /// <param name="request">请求</param>
    /// <param name="typeInfo">请求类型的序列化元数据</param>
    /// <returns>调用该操作的派发决定，可继续补上租户与业务键</returns>
    /// <exception cref="ArgumentException"><paramref name="operationId"/> 不合文法</exception>
    public static WebhookDispatch Invoke<TRequest>(string operationId, TRequest request, JsonTypeInfo<TRequest> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return Invoke(operationId, JsonSerializer.SerializeToUtf8Bytes(request, typeInfo));
    }
}
