// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Protocols.Webhooks.Receivers;
using XiHan.Framework.Protocols.Webhooks.Storage;

namespace XiHan.Framework.Protocols.Webhooks.Inbound;

/// <summary>
/// 验签、派发与调用的共用流程
/// </summary>
/// <remarks>
/// 端点、后台队列与重放共用：验签与处理的结果都回写存储；调用在新作用域里以服务身份经完整管道进行（<c>spec/protocol/webhooks.md</c>「处理方式」）。持有先存后应答方式的有界后台队列，由特性启动的后台循环逐个处理
/// </remarks>
internal sealed partial class WebhookProcessor
{
    /// <summary>
    /// 新作用域的工厂
    /// </summary>
    private readonly IServiceScopeFactory _scopes;

    /// <summary>
    /// 日志器
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 先存后应答方式的后台队列
    /// </summary>
    /// <remarks>
    /// 有界、单读者；写满时 <see cref="TryDefer"/> 返回假，不等待
    /// </remarks>
    private readonly Channel<DeferredWebhook> _deferred;

    /// <summary>
    /// 创建
    /// </summary>
    public WebhookProcessor(IServiceScopeFactory scopes, App app, WebhookReceiverTable receivers, WebhooksProtocolOptions options, TimeProvider clock, ILoggerFactory loggerFactory)
    {
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        App = app ?? throw new ArgumentNullException(nameof(app));
        Receivers = receivers ?? throw new ArgumentNullException(nameof(receivers));
        Options = options ?? throw new ArgumentNullException(nameof(options));
        Clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = (loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory))).CreateLogger<WebhookProcessor>();
        _deferred = Channel.CreateBounded<DeferredWebhook>(new BoundedChannelOptions(options.DeferredCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    }

    /// <summary>
    /// 应用
    /// </summary>
    /// <remarks>
    /// 端点据此判断是否在服务状态
    /// </remarks>
    public App App { get; }

    /// <summary>
    /// 接收方登记表
    /// </summary>
    public WebhookReceiverTable Receivers { get; }

    /// <summary>
    /// 选项
    /// </summary>
    public WebhooksProtocolOptions Options { get; }

    /// <summary>
    /// 时钟
    /// </summary>
    /// <remarks>
    /// 接收时刻、验签与处理时刻都按它取
    /// </remarks>
    public TimeProvider Clock { get; }

    /// <summary>
    /// 新作用域
    /// </summary>
    public AsyncServiceScope CreateScope() => _scopes.CreateAsyncScope();

    /// <summary>
    /// 验签并回写结果
    /// </summary>
    /// <remarks>
    /// 接收方抛出的异常（不是取消引起的）记 Error 日志，结果为 <see cref="KernelErrors.Unexpected"/>
    /// </remarks>
    /// <param name="services">当次的作用域</param>
    /// <param name="receiver">接收方</param>
    /// <param name="webhook">原始报文</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async ValueTask<Result> VerifyAsync(IServiceProvider services, IWebhookReceiver receiver, InboundWebhook webhook, CancellationToken cancellationToken)
    {
        Result outcome;
        try
        {
            outcome = await receiver.VerifyAsync(webhook, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogReceiverFailed(_logger, exception, webhook.Kind, webhook.Id, "verify");
            outcome = ReceiverFailed(webhook.Kind, "verify");
        }

        var result = new WebhookVerificationResult { Outcome = outcome, VerifiedAt = Clock.GetUtcNow() };
        await RecordAsync(services, webhook, "verification", store => store.RecordVerificationAsync(webhook.Id, result, CancellationToken.None)).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>
    /// 派发、调用操作并回写处理结果
    /// </summary>
    /// <param name="services">当次的作用域（解析存储）</param>
    /// <param name="receiver">接收方</param>
    /// <param name="webhook">验过的原始报文</param>
    /// <param name="attempt">第几次处理</param>
    /// <param name="live">是否在收到报文的请求内：只有这时调用来源带来源地址与 User-Agent</param>
    /// <param name="cancellationToken">取消令牌</param>
    public async ValueTask<WebhookProcessed> ProcessAsync(IServiceProvider services, IWebhookReceiver receiver, InboundWebhook webhook, int attempt, bool live, CancellationToken cancellationToken)
    {
        Result<WebhookDispatch> dispatched;
        try
        {
            dispatched = await receiver.DispatchAsync(webhook, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogReceiverFailed(_logger, exception, webhook.Kind, webhook.Id, "dispatch");
            dispatched = ReceiverFailed(webhook.Kind, "dispatch");
        }

        Result outcome;
        ReadOnlyMemory<byte> response = default;
        string? operationId = null;
        string? businessKey = null;
        if (!dispatched.TryGetValue(out var dispatch))
        {
            // 派发失败不调用操作：处理结果就是派发的错误
            outcome = dispatched.ToResult();
        }
        else
        {
            operationId = dispatch.OperationId;
            businessKey = dispatch.BusinessKey;
            if (dispatch.OperationId is null)
            {
                outcome = Result.Success();
            }
            else
            {
                var invoked = await InvokeAsync(webhook, dispatch, dispatch.OperationId, live, cancellationToken).ConfigureAwait(false);
                outcome = invoked.Outcome;
                response = invoked.IsSuccess ? invoked.Payload : default;
            }
        }

        var result = new WebhookProcessingResult
        {
            Outcome = outcome,
            Attempt = attempt,
            OperationId = operationId,
            BusinessKey = businessKey,
            ProcessedAt = Clock.GetUtcNow(),
        };
        await RecordProcessingAsync(services, webhook, result).ConfigureAwait(false);
        return new WebhookProcessed(result, response);
    }

    /// <summary>
    /// 回写处理结果
    /// </summary>
    /// <remarks>
    /// 失败只记 Error 日志
    /// </remarks>
    public ValueTask RecordProcessingAsync(IServiceProvider services, InboundWebhook webhook, WebhookProcessingResult result)
        => RecordAsync(services, webhook, "processing", store => store.RecordProcessingAsync(webhook.Id, result, CancellationToken.None));

    /// <summary>
    /// 放进后台队列
    /// </summary>
    /// <remarks>
    /// 队列满时返回假，不等待
    /// </remarks>
    public bool TryDefer(WebhookReceiverRegistration registration, InboundWebhook webhook)
        => _deferred.Writer.TryWrite(new DeferredWebhook(registration, webhook));

    /// <summary>
    /// 后台循环的执行体：逐个处理队列里的报文，收到停止信号即返回
    /// </summary>
    /// <remarks>
    /// 停止时还在队列里的报文留到下一次启动，进程退出则丢掉，存储里没有它们的处理结果，以重放补上
    /// </remarks>
    public async Task RunDeferredAsync(CancellationToken stopping)
    {
        try
        {
            while (await _deferred.Reader.WaitToReadAsync(stopping).ConfigureAwait(false))
            {
                while (!stopping.IsCancellationRequested && _deferred.Reader.TryRead(out var item))
                {
                    await ProcessDeferredAsync(item, stopping).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            // 停止信号：正常返回，由后台循环收尾
        }
    }

    /// <summary>
    /// 处理后台队列里的一条
    /// </summary>
    /// <remarks>
    /// 新作用域里解析接收方，作为首次处理派发并调用，不再验签。意外异常记日志后继续下一条，一条坏报文不让循环停下
    /// </remarks>
    private async Task ProcessDeferredAsync(DeferredWebhook item, CancellationToken stopping)
    {
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var receiver = item.Registration.Resolve(scope.ServiceProvider);
            await ProcessAsync(scope.ServiceProvider, receiver, item.Webhook, attempt: 1, live: false, stopping).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !stopping.IsCancellationRequested)
        {
            LogDeferredFailed(_logger, exception, item.Webhook.Kind, item.Webhook.Id);
        }
    }

    /// <summary>
    /// 以服务身份经完整管道调用操作
    /// </summary>
    /// <remarks>
    /// 新作用域、新上下文：主体是 <see cref="WebhookIdentity.Scheme"/> 方案下以类型为 ID 的服务主体，调用不带凭据，Authenticate 阶段保留它；关联 ID 是报文标识；给了租户时经 Baggage 交给 Tenant 阶段解析，没给时声明为平台调用。没有给追踪载体，并入宿主当前的 Activity（请求内是请求的 Span）
    /// </remarks>
    private async ValueTask<OperationResponse> InvokeAsync(InboundWebhook webhook, WebhookDispatch dispatch, string operationId, bool live, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var baggage = new Dictionary<string, string>(StringComparer.Ordinal) { [BaggageKeys.Correlation] = webhook.Id };
        if (dispatch.Tenant is { } tenant)
        {
            baggage[BaggageKeys.Tenant] = tenant;
        }

        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Baggage = baggage }, cancellationToken);
        context.SetSecurity(new SecurityContext { Principal = new Principal(webhook.Kind, WebhookIdentity.Scheme), Tenant = null });
        if (dispatch.Tenant is null)
        {
            context.MarkPlatformCall();
        }

        context.SetOrigin(new InvocationOrigin
        {
            Protocol = InvocationProtocols.Webhooks,
            Target = webhook.Kind,
            RemoteAddress = live ? webhook.RemoteAddress : null,
            UserAgent = live && webhook.Header("User-Agent").TryGetValue(out var userAgent) ? userAgent : null,
        });
        var invoker = scope.ServiceProvider.GetRequiredService<IOperationInvoker>();
        return await invoker.InvokeAsync(context, new OperationRequest(operationId, dispatch.Payload)).ConfigureAwait(false);
    }

    /// <summary>
    /// 回写一项结果
    /// </summary>
    /// <remarks>
    /// 回写用不可取消的令牌：处理已经完成，请求断开或停止信号不该让结果丢掉。存储故障只记 Error 日志、不改变应答：失败的应答只会让发送方再处理一次，记录与实际不符时以重放补上（<c>spec/protocol/webhooks.md</c>「存储」）
    /// </remarks>
    private async ValueTask RecordAsync(IServiceProvider services, InboundWebhook webhook, string stage, Func<IInboundWebhookStore, ValueTask> write)
    {
        try
        {
            await write(services.GetRequiredService<IInboundWebhookStore>()).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            LogRecordFailed(_logger, exception, webhook.Kind, webhook.Id, stage);
        }
    }

    /// <summary>
    /// 接收方抛出异常时的结果
    /// </summary>
    private static Error ReceiverFailed(string kind, string stage)
        => Error.Unexpected(KernelErrors.Unexpected, WebhooksMessages.ReceiverFailed, MessageArguments.Of(("kind", kind), ("stage", stage)));

    /// <summary>
    /// 记录接收方抛出的异常
    /// </summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "The webhook receiver of kind '{Kind}' threw during '{Stage}' for webhook '{Id}'.")]
    private static partial void LogReceiverFailed(ILogger logger, Exception exception, string kind, string id, string stage);

    /// <summary>
    /// 记录回写存储失败
    /// </summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "The {Stage} result of webhook '{Id}' of kind '{Kind}' could not be written to the store.")]
    private static partial void LogRecordFailed(ILogger logger, Exception exception, string kind, string id, string stage);

    /// <summary>
    /// 记录后台处理的意外异常
    /// </summary>
    [LoggerMessage(Level = LogLevel.Error, Message = "The deferred processing of webhook '{Id}' of kind '{Kind}' failed unexpectedly.")]
    private static partial void LogDeferredFailed(ILogger logger, Exception exception, string kind, string id);
}
