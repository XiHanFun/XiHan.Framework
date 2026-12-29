// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Caches;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Caching.Abstractions.Idempotency;

/// <summary>
/// Idempotency 阶段的中间件
/// </summary>
/// <remarks>
/// Baggage 里有 <see cref="BaggageKeys.IdempotencyKey"/> 时，按（租户、主体、键）在 <see cref="ISharedCache"/> 的存储里去重。首次调用写入"处理中"标记并执行，完成后用调用结果替换标记（操作调用另记操作 ID 与成功的响应）；处理中的重复调用返回 <see cref="CachingErrors.IdempotentInProgress"/>；已完成的重复调用直接回放结果、不执行处理器，操作调用同时还原响应对象，记录属于另一个调用时返回 <see cref="CachingErrors.IdempotentMismatch"/>。处理器抛出异常时清除标记，允许重试；处理器成功而响应写不出时，用写不出的错误（与 XGI 入口相同的 <see cref="KernelErrors.Unexpected"/>）替换标记并作为本次调用的结果，重试回放同一个错误（RFC-0006 幂等第 2 条，ADR-0324），并经调用作用域里的 <see cref="ILoggerFactory"/> 记一条错误日志（ADR-0329）
/// </remarks>
/// <param name="options">结果与「处理中」标记的保留时间</param>
[ApiLevel(Stability.Stable, "5.0")]
public sealed partial class IdempotencyMiddleware(IdempotencyOptions options) : IPipelineMiddleware
{
    /// <summary>
    /// 上下文项键：标记本次调用的结果来自回放
    /// </summary>
    private static readonly ContextItemKey<bool> _replayedKey = new("xihan.idempotency.replayed");

    /// <summary>
    /// 幂等选项（结果与"处理中"标记的保留时间）
    /// </summary>
    private readonly IdempotencyOptions _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>
    /// 本次调用的结果是否来自回放
    /// </summary>
    /// <param name="context">调用上下文</param>
    /// <returns>结果来自回放为真；本次真正执行了处理器为假</returns>
    public static bool WasReplayed(InvocationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Find(_replayedKey).ValueOr(false);
    }

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);
        // 没有带幂等键：这次调用不去重，直接往下执行
        if (!context.TryGetBaggage(BaggageKeys.IdempotencyKey, out var idempotencyKey))
        {
            await nextStep(context).ConfigureAwait(false);
            return;
        }

        // 作用域键 = 租户 + 主体 + 幂等键：不同租户或用户即使提交相同的键也互不回放对方的结果。
        // 主体 ID 带长度前缀：它能含冒号，直接拼接时主体 a:b 配键 c 与主体 a 配键 b:c 是同一个键（ADR-0205）；
        // 租户 ID 不含冒号，匿名记为 -（长度前缀以数字开头，不会与它混淆）
        var security = context.GetSecurity();
        var principal = security.Principal.Id is { } id ? $"{id.Length.ToString(CultureInfo.InvariantCulture)}.{id}" : "-";
        var scoped = $"idem:{security.Tenant?.Id ?? "-"}:{principal}:{idempotencyKey}";
        // 幂等键拼进去之后不是合法的缓存键：按参数错误拒绝，不执行处理器
        if (!CacheKey.IsValid(scoped))
        {
            context.SetOutcome(Error.Validation(CachingErrors.InvalidKey, CachingMessages.InvalidIdempotencyKey));
            return;
        }

        var key = new CacheKey(scoped);
        var store = context.Services.GetRequiredService<ISharedCache>().Store;
        var marker = Serialize(IdempotencyRecord.InProgress);

        // 原子的"不存在才写"决定谁是首次调用：只有写入成功的调用者执行处理器，其余走下面的读取分支
        if (await store.TryAddAsync(key, marker, CacheEntryOptions.Expires(_options.InProgressTimeToLive), context.CancellationToken).ConfigureAwait(false))
        {
            try
            {
                await nextStep(context).ConfigureAwait(false);
            }
            catch
            {
                // 处理器抛出异常时清除自己的标记以允许重试：按值比较删，避免误删标记过期后他人写入的新记录；
                // 用 None 保证调用已取消时也能清理
                await store.TryRemoveAsync(key, marker, CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            // 处理完成后用结果替换"处理中"标记；没有显式结果视为成功。响应写不出时 Complete 已把结果换成写不出的错误，记下的也是它
            var outcome = context.FindOutcome().ValueOr(Result.Success());
            // 副作用已经发生：调用方此刻断开也要记下结果，否则标记过期后的重试会再执行一次
            await store.SetAsync(key, Serialize(Complete(context, outcome)), CacheEntryOptions.Expires(_options.TimeToLive), CancellationToken.None).ConfigureAwait(false);
            return;
        }

        // 标记已存在：读出记录判断是仍在处理还是已完成
        var existing = await store.GetAsync(key, context.CancellationToken).ConfigureAwait(false);
        if (!existing.TryGetValue(out var data))
        {
            // 标记在两次操作之间过期：当作处理中，让调用方稍后重试
            context.SetOutcome(Error.Conflict(CachingErrors.IdempotentInProgress, CachingMessages.IdempotentRecentlyCompleted));
            return;
        }

        var record = JsonSerializer.Deserialize(data.Span, CachingJsonContext.Default.IdempotencyRecord)
            ?? throw new InvalidOperationException("The idempotency record is corrupted.");
        // 首次调用还在处理：返回冲突，让调用方稍后再试
        if (record.IsInProgress)
        {
            context.SetOutcome(Error.Conflict(CachingErrors.IdempotentInProgress, CachingMessages.IdempotentInProgress));
            return;
        }

        // 已完成：直接回放记录的结果，不再执行处理器
        context.SetOutcome(Replay(context, record));
    }

    /// <summary>
    /// 由首次调用的结果生成已完成记录
    /// </summary>
    /// <remarks>
    /// 操作调用记下操作 ID；成功且上下文里有响应对象时按描述编成 XGI 的 JSON 一起记（已经过响应过滤，与首次调用拿到的一致）。编出的是空载荷时记下没有响应体（ADR-0318）。
    /// 响应写不出（<see cref="OperationDescriptor.EncodeResponse"/> 抛出，或编出的不是 JSON 文本）时把写不出的错误设为本次调用的结果，记下的是这个失败（ADR-0324）
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="outcome">首次调用的结果</param>
    /// <returns>要写进存储、供之后重试回放的记录</returns>
    private static IdempotencyRecord Complete(InvocationContext context, Result outcome)
    {
        var record = IdempotencyRecord.From(outcome);
        // 不是操作调用：没有操作 ID 与响应可记，只记结果
        if (!context.FindOperation().TryGetValue(out var operation))
        {
            return record;
        }

        // 失败的调用，或成功但没有响应对象：记下操作 ID 与结果就够了
        if (!outcome.IsSuccess || !context.FindOperationResponse().TryGetValue(out var response))
        {
            return record with { Operation = operation.Id };
        }

        // 成功且有响应：把响应编成 JSON 一起记，回放时交还同样的内容
        JsonElement json;
        try
        {
            var encoded = operation.EncodeResponse(response);
            if (encoded.IsEmpty)
            {
                // 空载荷表示没有响应体（插件代理交回的，plugin/invocation.md §1）：不是 JSON 文本，不能当 JSON 解析；记下没有响应体，回放时交出同样的空载荷（RFC-0006 幂等第 2 条，ADR-0318）
                return record with { Operation = operation.Id, EmptyResponse = true };
            }

            using var document = JsonDocument.Parse(encoded);
            json = document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 操作已经执行、响应写不出（NaN、孤立的代理项、超过 64 层、重复成员）：不清除标记（那样重试会再执行一次），
            // 也不让异常把「处理中」的标记留到过期；与 XGI 入口写不出时同一个错误（RFC-0011 规则 10「编码」），作本次调用的结果并记下，
            // 重试回放它、不再执行（RFC-0006 幂等第 2 条，ADR-0324）
            var failure = Error.Unexpected(KernelErrors.Unexpected, KernelMessages.UnhandledException, null, exception is FrameworkException framework ? framework.ToError() : null);
            // 异常没有抛出管道，Observe 阶段不会为它记日志：这里记一条，只带操作 ID、调用与错误码，不带响应的内容（ADR-0329）；
            // 日志器在这条少见的路径上才取；手工装配、没有日志工厂的容器不记
            if (context.Services.GetService<ILoggerFactory>() is { } loggerFactory)
            {
                LogUnrecordableResponse(loggerFactory.CreateLogger<IdempotencyMiddleware>(), exception, operation.Id, context.TraceId, failure.Code);
            }

            context.SetOutcome(failure);
            return IdempotencyRecord.From(failure) with { Operation = operation.Id };
        }

        return record with { Operation = operation.Id, Response = json };
    }

    /// <summary>
    /// 回放已完成的记录
    /// </summary>
    /// <remarks>
    /// 记录必须属于同一个操作（都不是操作调用时都为空），否则返回 <see cref="CachingErrors.IdempotentMismatch"/>；成功的操作调用把记录的响应解码放回上下文，调用器与宿主端点据此返回首次调用的响应。记下没有响应体的按描述解码空载荷：插件代理得到同样的空载荷，类型化的描述解码失败、同样返回 <see cref="CachingErrors.IdempotentMismatch"/>
    /// </remarks>
    /// <param name="context">调用上下文</param>
    /// <param name="record">存储里已完成的记录</param>
    /// <returns>首次调用的结果；记录不属于本次操作或响应还原不了时为冲突错误</returns>
    private static Result Replay(InvocationContext context, IdempotencyRecord record)
    {
        var current = context.FindOperation();
        var operationId = current.TryGetValue(out var descriptor) ? descriptor.Id : null;
        if (!string.Equals(record.Operation, operationId, StringComparison.Ordinal))
        {
            // 同一个键被另一个操作或非操作调用用过：把别人的结果当成本次的结果回放会让调用方拿到错误的响应
            return Error.Conflict(CachingErrors.IdempotentMismatch, CachingMessages.IdempotentKeyReused, MessageArguments.Of(("operation", operationId ?? "-"), ("recorded", record.Operation ?? "-")));
        }

        var outcome = record.ToResult();
        // 成功的操作调用还要把首次的响应还原出来；失败的与非操作调用只回放结果
        if (outcome.IsSuccess && descriptor is not null)
        {
            ReadOnlyMemory<byte> payload;
            // 取出记录里的响应载荷；三种情况：有 JSON、明确记着没有响应体、两者都没有
            if (record.Response is { } json)
            {
                payload = Encoding.UTF8.GetBytes(json.GetRawText());
            }
            else if (record.EmptyResponse)
            {
                // 与首次调用交回的同一个空载荷，由描述决定能否还原：插件代理原样包回，类型化的描述解码失败（RFC-0006 幂等第 4 条，ADR-0318）
                payload = ReadOnlyMemory<byte>.Empty;
            }
            else
            {
                return Unavailable(descriptor.Id, "the record has no response");
            }

            var decoded = descriptor.DecodeResponse(payload);
            // 记录的响应按现在的描述解不出来：不交出残缺的结果，返回冲突
            if (!decoded.TryGetValue(out var response))
            {
                return Unavailable(descriptor.Id, decoded.Error!.Message);
            }

            context.SetOperationResponse(response);
        }

        // 打上回放标记，调用方据此知道处理器没有执行
        context.Set(_replayedKey, true);
        return outcome;
    }

    /// <summary>
    /// 构造记录的响应无法回放的错误
    /// </summary>
    /// <param name="operation">操作 ID</param>
    /// <param name="reason">无法回放的原因，英文，写进错误参数</param>
    /// <returns>冲突错误</returns>
    private static Error Unavailable(string operation, string reason)
        => Error.Conflict(CachingErrors.IdempotentMismatch, CachingMessages.IdempotentResponseUnavailable, MessageArguments.Of(("operation", operation), ("reason", reason)));

    /// <summary>
    /// 记录幂等记录写不出的响应
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="exception">异常</param>
    /// <param name="operation">操作 ID</param>
    /// <param name="traceId">所属调用的 trace-id</param>
    /// <param name="code">作为本次调用结果的错误码</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The response of operation '{Operation}' could not be written for the idempotency record; invocation '{TraceId}' ends with '{Code}', and retries replay it.")]
    private static partial void LogUnrecordableResponse(ILogger logger, Exception exception, string operation, string traceId, string code);

    /// <summary>
    /// 用源生成上下文把记录序列化为 UTF-8 JSON 字节
    /// </summary>
    /// <param name="record">要写进存储的幂等记录</param>
    /// <returns>记录的 UTF-8 JSON 字节</returns>
    private static ReadOnlyMemory<byte> Serialize(IdempotencyRecord record)
        => JsonSerializer.SerializeToUtf8Bytes(record, CachingJsonContext.Default.IdempotencyRecord);
}
