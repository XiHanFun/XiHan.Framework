// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Operations;

/// <summary>
/// 调用上下文里的操作信息
/// </summary>
/// <remarks>
/// 当前调用的操作描述（供 Authorize、Validate 等阶段与协议适配器读取）与执行后的响应对象
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class OperationInvocationExtensions
{
    /// <summary>
    /// 当前调用的操作描述
    /// </summary>
    private static readonly ContextItemKey<OperationDescriptor> _operationKey = new("xihan.operation");

    /// <summary>
    /// 当前调用的原始载荷（UTF-8 JSON）
    /// </summary>
    private static readonly ContextItemKey<ReadOnlyMemory<byte>> _payloadKey = new("xihan.operation.payload");

    /// <summary>
    /// 当前调用延迟读取的载荷来源
    /// </summary>
    private static readonly ContextItemKey<OperationPayloadSource> _payloadSourceKey = new("xihan.operation.payload-source");

    /// <summary>
    /// 当前调用的请求对象（解码后）
    /// </summary>
    private static readonly ContextItemKey<object> _requestKey = new("xihan.operation.request");

    /// <summary>
    /// 执行成功后的响应对象
    /// </summary>
    private static readonly ContextItemKey<object> _responseKey = new("xihan.operation.response");

    /// <summary>
    /// 当前操作执行到了哪一步
    /// </summary>
    private static readonly ContextItemKey<OperationProgress> _progressKey = new("xihan.operation.progress");

    /// <summary>
    /// 把本次调用要执行的操作放进上下文
    /// </summary>
    /// <remarks>
    /// 调用器与宿主在管道开始前设置
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">操作描述符</param>
    public static void SetOperation(this InvocationContext context, OperationDescriptor descriptor) => context.Set(_operationKey, descriptor);

    /// <summary>
    /// 取本次调用的操作描述
    /// </summary>
    /// <remarks>
    /// 不是操作调用时无值
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <returns>操作描述；不是操作调用时无值</returns>
    public static Maybe<OperationDescriptor> FindOperation(this InvocationContext context) => context.Find(_operationKey);

    /// <summary>
    /// 把本次调用的原始载荷（UTF-8 JSON，空表示 <c>{}</c>）放进上下文
    /// </summary>
    /// <remarks>
    /// 调用器与宿主在管道开始前设置，Validate 阶段据此校验 Schema 并解码
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="payload">UTF-8 JSON 载荷，空表示 <c>{}</c></param>
    public static void SetOperationPayload(this InvocationContext context, ReadOnlyMemory<byte> payload) => context.Set(_payloadKey, payload);

    /// <summary>
    /// 取本次调用的原始载荷
    /// </summary>
    /// <remarks>
    /// 类型化调用没有载荷时无值
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <returns>载荷；没有放进过时无值</returns>
    public static Maybe<ReadOnlyMemory<byte>> FindOperationPayload(this InvocationContext context) => context.Find(_payloadKey);

    /// <summary>
    /// 放入延迟读取的载荷来源
    /// </summary>
    /// <remarks>
    /// 宿主在管道开始前设置，代替进管道前就读请求体：Validate 阶段（Authorize 之后）才读，没有认证、没有权限或被限流的调用不会让宿主缓冲请求体（ADR-0176）
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="source">读取载荷的方法，最多调用一次</param>
    public static void SetOperationPayloadSource(this InvocationContext context, OperationPayloadSource source)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(source);
        context.Set(_payloadSourceKey, source);
    }

    /// <summary>
    /// 解析本次调用的原始载荷
    /// </summary>
    /// <remarks>
    /// 已有载荷直接返回；没有而有载荷来源时读一次并放进上下文（之后再调用直接返回它）；读取失败返回该失败；两者都没有时无值。Validate 阶段先调用它；关掉内置中间件、没有 Validate 阶段时，由执行操作的一方调用
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <returns>载荷，两种来源都没有时成功且无值；读取失败时为该失败</returns>
    public static async ValueTask<Result<Maybe<ReadOnlyMemory<byte>>>> ResolveOperationPayloadAsync(this InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 已经有载荷：调用器直接给的，或前面已读过一次
        if (context.Find(_payloadKey).TryGetValue(out var present))
        {
            return Maybe.Some(present);
        }

        // 没有载荷也没有来源：类型化调用或宿主自己绑定，没有可读的内容
        if (!context.Find(_payloadSourceKey).TryGetValue(out var source))
        {
            return Maybe.None<ReadOnlyMemory<byte>>();
        }

        var read = await source(context.CancellationToken).ConfigureAwait(false);
        // 宿主读不出请求体：把原因作为这次调用的失败
        if (!read.TryGetValue(out var payload))
        {
            return read.Error!;
        }

        // 记进上下文，后面的阶段不再重复读
        context.Set(_payloadKey, payload);
        return Maybe.Some(payload);
    }

    /// <summary>
    /// 记录解码后的请求对象，供 Validate 等后续阶段检查
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="request">解码后的请求对象</param>
    public static void SetOperationRequest(this InvocationContext context, object request) => context.Set(_requestKey, request);

    /// <summary>
    /// 取解码后的请求对象
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>请求对象；还没解码时无值</returns>
    public static Maybe<object> FindOperationRequest(this InvocationContext context) => context.Find(_requestKey);

    /// <summary>
    /// 记录执行成功的响应对象
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="response">执行成功的响应对象</param>
    public static void SetOperationResponse(this InvocationContext context, object response) => context.Set(_responseKey, response);

    /// <summary>
    /// 取执行成功的响应对象
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>响应对象；没有执行成功时无值</returns>
    public static Maybe<object> FindOperationResponse(this InvocationContext context) => context.Find(_responseKey);

    /// <summary>
    /// 换上一个新的操作，前一个操作留下的载荷、请求与响应都清掉
    /// </summary>
    /// <remarks>
    /// 几样要一起换：只换描述的话，后一个操作会执行前一个的请求，或按前一个的载荷校验
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">接着要执行的操作</param>
    internal static void BeginOperation(this InvocationContext context, OperationDescriptor descriptor)
    {
        context.SetOperation(descriptor);
        context.Items.Remove(_payloadKey);
        context.Items.Remove(_payloadSourceKey);
        context.Items.Remove(_requestKey);
        context.Items.Remove(_responseKey);
        context.Items.Remove(_progressKey);
    }

    /// <summary>
    /// 记录当前操作执行到了哪一步
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="progress">执行到了哪一步</param>
    internal static void SetOperationProgress(this InvocationContext context, OperationProgress progress) => context.Set(_progressKey, progress);

    /// <summary>
    /// 上下文里是不是这次调用自己的、还没开始执行的这个操作
    /// </summary>
    /// <remarks>
    /// 宿主端点走这条路：描述与载荷在管道开始前放好，请求由 Validate 阶段解码，端点再以 <c>ExecuteAsync</c> 执行它
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="descriptor">要执行的操作</param>
    /// <returns>是同一个操作且还没开始执行为真</returns>
    internal static bool IsOperationPending(this InvocationContext context, OperationDescriptor descriptor)
        => context.Find(_operationKey).TryGetValue(out var current) && ReferenceEquals(current, descriptor) && !context.Find(_progressKey).HasValue;

    /// <summary>
    /// 取下这次调用自己的操作的状态，留着执行完另一个操作之后放回
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>操作的状态；调用不是操作调用时为 <see langword="null"/></returns>
    internal static OperationState? CaptureOperation(this InvocationContext context)
    {
        // 没有操作，或只有之前在其中执行过的一个：没有要恢复的
        if (!context.Find(_operationKey).TryGetValue(out var descriptor)
            || (context.Find(_progressKey).TryGetValue(out var progress) && ReferenceEquals(progress, OperationProgress.Detached)))
        {
            return null;
        }

        return new OperationState(descriptor, Item(_payloadKey), Item(_payloadSourceKey), Item(_requestKey), Item(_responseKey), Item(_progressKey));

        object? Item(object key) => context.Items.TryGetValue(key, out var value) ? value : null;
    }

    /// <summary>
    /// 放回 <see cref="CaptureOperation"/> 取下的状态
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <param name="state">取下的状态</param>
    internal static void RestoreOperation(this InvocationContext context, OperationState state)
    {
        context.BeginOperation(state.Descriptor);
        Put(_payloadKey, state.Payload);
        Put(_payloadSourceKey, state.PayloadSource);
        Put(_requestKey, state.Request);
        Put(_responseKey, state.Response);
        Put(_progressKey, state.Progress);

        void Put(object key, object? value)
        {
            // 取下时就没有的保持没有
            if (value is not null)
            {
                context.Items[key] = value;
            }
        }
    }
}
