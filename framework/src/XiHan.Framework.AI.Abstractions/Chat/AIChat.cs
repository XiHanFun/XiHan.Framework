// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions.Guardrails;
using XiHan.Framework.AI.Abstractions.Prompts;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.AI.Abstractions.Tools;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Chat;

/// <summary>
/// <see cref="IAIChat"/> 的实现
/// </summary>
/// <remarks>
/// 工具绑定到当前调用（没有时为本作用域新建的上下文），护栏按登记顺序检查全部消息；请求没写 Provider 时取目录的 <see cref="IAIProviderCatalog.DefaultProvider"/>，不读配置
/// 调用 Provider 时把它的 <see cref="AIProviderOptions.Timeout"/> 按注入的 <see cref="TimeProvider"/> 落成超时令牌、与调用方令牌链接后交给它，
/// 超时与取消按令牌归因（RFC-0022「超时与取消」）
/// </remarks>
internal sealed partial class AIChat : IAIChat
{
    /// <summary>
    /// Provider 目录
    /// </summary>
    private readonly IAIProviderCatalog _providers;

    /// <summary>
    /// 提示词目录
    /// </summary>
    private readonly IAIPromptCatalog _prompts;

    /// <summary>
    /// 工具目录
    /// </summary>
    private readonly IAIToolCatalog _tools;

    /// <summary>
    /// 护栏（登记顺序）
    /// </summary>
    private readonly IReadOnlyList<IAIGuardrail> _guardrails;

    /// <summary>
    /// 当前调用
    /// </summary>
    private readonly IInvocationAccessor _invocation;

    /// <summary>
    /// 本作用域的服务
    /// </summary>
    private readonly IServiceProvider _services;

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// Provider 的超时令牌按它计时，测试推进虚拟时间即触发
    /// </remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="providers">Provider 目录</param>
    /// <param name="prompts">提示词目录</param>
    /// <param name="tools">工具目录</param>
    /// <param name="guardrails">护栏，按登记顺序执行</param>
    /// <param name="invocation">当前调用的访问器，工具绑定到它</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="services">服务提供者</param>
    /// <param name="loggerFactory">日志工厂</param>
    public AIChat(IAIProviderCatalog providers, IAIPromptCatalog prompts, IAIToolCatalog tools, IEnumerable<IAIGuardrail> guardrails, IInvocationAccessor invocation, TimeProvider timeProvider, IServiceProvider services, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger<AIChat>();
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _prompts = prompts ?? throw new ArgumentNullException(nameof(prompts));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _guardrails = (guardrails ?? throw new ArgumentNullException(nameof(guardrails))).ToList();
        _invocation = invocation ?? throw new ArgumentNullException(nameof(invocation));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <inheritdoc />
    public async ValueTask<Result<ChatResponse>> CompleteAsync(AIChatRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // 第一步：备好消息、工具、护栏检查与客户端；任何一项不通过都还没有调用模型
        var prepared = await PrepareAsync(request, cancellationToken).ConfigureAwait(false);
        if (!prepared.TryGetValue(out var call))
        {
            return prepared.Error!;
        }

        // 时限覆盖 Provider 的整次调用，含它自己的函数调用循环：工具拿到的也是这个链接令牌
        using var timeout = new ProviderTimeout(call.Timeout, _timeProvider, cancellationToken);
        ChatResponse response;
        // 第二步：调用模型，按令牌区分超时、调用方取消与其他失败
        try
        {
            response = await call.Client.GetResponseAsync(call.Messages, call.Options, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (timeout.IsTimeout(exception))
        {
            // 时限到了：报告模型超时，不按取消抛出
            return Timeout(call.Provider);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 连不上、鉴权失败等：报告模型不可用，完整异常只进日志；调用方自己的取消不在这里接，照常抛出
            return ModelErrors.Unavailable(_logger, call.Provider, exception);
        }

        // 正常返回但超时令牌已触发：应答可能是截断的，同样按超时报告
        if (timeout.ReturnedAfterTimeout())
        {
            return Timeout(call.Provider);
        }

        // 输出方向只在非流式调用上有：拿到完整响应才检查，被拦下就不交给调用方
        if (!request.SkipGuardrails && await GuardAsync(GuardrailDirection.Output, [.. response.Messages], cancellationToken).ConfigureAwait(false) is { IsFailure: true } rejected)
        {
            return rejected.Error!;
        }

        return response;
    }

    /// <inheritdoc />
    public async ValueTask<Result<IAsyncEnumerable<ChatResponseUpdate>>> StreamAsync(AIChatRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var prepared = await PrepareAsync(request, cancellationToken).ConfigureAwait(false);
        return prepared.TryGetValue(out var call) ? Result.Success(StreamCoreAsync(call, cancellationToken)) : prepared.Error!;
    }

    /// <summary>
    /// 流式调用
    /// </summary>
    /// <remarks>
    /// 时限是等每个更新（含第一个）的时长：只在等 Provider 时计时，调用方处理更新的时间不算，流的总时长不限
    /// 超时以 <see cref="TimeoutException"/> 抛出（流已交给调用方，不能再返回结果），调用方取消抛出 <see cref="OperationCanceledException"/>，其余异常原样抛出
    /// </remarks>
    /// <param name="call">准备好的调用</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>模型逐段返回的更新</returns>
    private async IAsyncEnumerable<ChatResponseUpdate> StreamCoreAsync(PreparedCall call, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // 创建时不计时：每次等更新之前才开始
        using var timeout = new ProviderTimeout(call.Timeout, _timeProvider, cancellationToken, armed: false);
        var updates = call.Client.GetStreamingResponseAsync(call.Messages, call.Options, timeout.Token).GetAsyncEnumerator(timeout.Token);
        await using (updates.ConfigureAwait(false))
        {
            // 每轮取一个更新：开始计时 → 等待 → 停止计时 → 交给调用方
            while (true)
            {
                bool moved;
                timeout.Arm();
                try
                {
                    moved = await updates.MoveNextAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not TimeoutException && timeout.IsTimeout(exception))
                {
                    // 等这个更新超过时限：转成超时异常；本来就是 TimeoutException 的原样抛出
                    throw timeout.Exceeded(call.Provider, exception);
                }
                finally
                {
                    // 拿到更新或出错都停止计时，调用方处理更新的时间不计入
                    timeout.Disarm();
                }

                // 等这一个更新期间超时令牌已触发：Provider 交出的更新或结束可能是接住取消之后的（截断的流），与抛出同一个回答
                if (timeout.ReturnedAfterTimeout())
                {
                    throw timeout.Exceeded(call.Provider, null);
                }

                // 流正常结束
                if (!moved)
                {
                    yield break;
                }

                yield return updates.Current;
            }
        }
    }

    /// <summary>
    /// 提示词 → 工具 → 护栏 → Provider
    /// </summary>
    /// <param name="request">聊天请求</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>准备好的调用；提示词、工具或 Provider 找不到、提示词缺参数或被护栏拦下时为对应的错误</returns>
    private async ValueTask<Result<PreparedCall>> PrepareAsync(AIChatRequest request, CancellationToken cancellationToken)
    {
        // 第一步：拼消息。指明了提示词就渲染成首条 System 消息，请求的消息跟在后面
        var messages = new List<ChatMessage>(request.Messages.Count + 1);
        if (request.Prompt is not null)
        {
            // 提示词没有登记
            if (!_prompts.Find(request.Prompt).TryGetValue(out var template))
            {
                return Error.NotFound(AIErrors.PromptNotFound, AIMessages.PromptNotFound, MessageArguments.Of(("name", request.Prompt)));
            }

            var rendered = template.Render(request.PromptArguments);
            // 提示词缺参数：原样返回渲染的错误
            if (!rendered.TryGetValue(out var system))
            {
                return rendered.Error!;
            }

            messages.Add(new ChatMessage(ChatRole.System, system));
        }

        messages.AddRange(request.Messages);

        // 第二步：请求点名了工具或附带了工具才写进选项
        var options = request.Options;
        if (request.Tools.Count > 0 || request.ExtraTools.Count > 0)
        {
            var picked = SelectTools(request, cancellationToken);
            // 点名的工具不存在，或附带的工具重名：原样返回错误
            if (!picked.TryGetValue(out var selected))
            {
                return picked.Error!;
            }

            // 在选项的副本上写入工具，不改调用方传入的对象
            options = options?.Clone() ?? new ChatOptions();
            options.Tools = selected;
        }

        // 第三步：调用模型之前过输入护栏，被拦下就到此为止；请求可以声明跳过
        if (!request.SkipGuardrails && await GuardAsync(GuardrailDirection.Input, messages, cancellationToken).ConfigureAwait(false) is { IsFailure: true } blocked)
        {
            return blocked.Error!;
        }

        // 第四步：定下 Provider，解析客户端并取它的时限
        // 默认名问目录而不是读配置：应用替换的目录（如落库的目录）有自己的默认名；名字在这里取定一次，解析、时限与错误细节都用同一个名字
        var provider = request.Provider ?? _providers.DefaultProvider;
        if (provider is null)
        {
            return AIProviderCatalog.DefaultMissing();
        }

        var client = _providers.ResolveChatClient(provider);
        // Provider 未配置、种类没有工厂或创建失败：原样返回错误
        if (!client.TryGetValue(out var resolved))
        {
            return client.Error!;
        }

        // 时限取同一个 Provider 的配置：目录解析得出客户端就查得到它，查不到是目录前后不一致，按未配置报告而不是换个缺省时限
        return _providers.Find(provider).TryGetValue(out var settings)
            ? new PreparedCall(resolved, messages, options, provider, settings.Timeout)
            : AIProviderCatalog.NotFound(provider);
    }

    /// <summary>
    /// 选出这次请求的工具：先是点名的目录工具，再是附带的工具
    /// </summary>
    /// <param name="request">聊天请求</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>要交给模型的工具；点名的不在目录里为 <c>AI_NOTFOUND_003</c>，附带的重名为 <c>AI_VALIDATION_001</c></returns>
    private Result<List<AITool>> SelectTools(AIChatRequest request, CancellationToken cancellationToken)
    {
        var selected = new List<AITool>(request.Tools.Count + request.ExtraTools.Count);
        // 只附带了工具时不用碰目录
        if (request.Tools.Count > 0)
        {
            // 工具绑定到当前调用：没有环境调用时用本作用域新建一个，取消令牌为本次调用的令牌
            var caller = _invocation.Current.ValueOr(App.CreateContext(_services, cancellationToken));
            var bound = _tools.Bind(caller);
            foreach (var name in request.Tools)
            {
                var tool = bound.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
                // 点名的工具不在目录里：整个请求失败，不悄悄少带一个
                if (tool is null)
                {
                    return Error.NotFound(AIErrors.ToolNotFound, AIMessages.ToolNotFound, MessageArguments.Of(("name", name)));
                }

                selected.Add(tool);
            }
        }

        foreach (var extra in request.ExtraTools)
        {
            // 模型按名字发起调用，重名就分不清该执行哪一个：整个请求失败，参数带出撞名的两方
            if (selected.Find(tool => string.Equals(tool.Name, extra.Name, StringComparison.Ordinal)) is { } existing)
            {
                return Error.Validation(AIErrors.RequestInvalid, AIMessages.ToolDuplicate, MessageArguments.Of(("name", extra.Name), ("first", OwnerOf(existing)), ("second", OwnerOf(extra))));
            }

            selected.Add(extra);
        }

        return selected;
    }

    /// <summary>
    /// 工具的来源，撞名时写进错误
    /// </summary>
    /// <param name="tool">工具</param>
    /// <returns>操作工具为操作 ID，其余为类型名</returns>
    private static string OwnerOf(AITool tool)
        => tool is OperationAIFunction operation ? operation.OperationId : tool.GetType().FullName ?? tool.Name;

    /// <summary>
    /// 超时
    /// </summary>
    /// <param name="provider">Provider 名</param>
    /// <returns>模型超时的错误</returns>
    private static Error Timeout(string provider)
        => new(AIErrors.ModelTimeout, AIMessages.ModelTimeout, MessageArguments.Of(("provider", provider)));

    /// <summary>
    /// 准备好的调用
    /// </summary>
    /// <param name="Client">聊天客户端</param>
    /// <param name="Messages">发给模型的消息：渲染后的系统提示加请求消息</param>
    /// <param name="Options">模型选项；请求没带选项也没带工具时为 <see langword="null"/></param>
    /// <param name="Provider">Provider 名，写进错误细节</param>
    /// <param name="Timeout">这个 Provider 的时限</param>
    private sealed record PreparedCall(IChatClient Client, List<ChatMessage> Messages, ChatOptions? Options, string Provider, TimeSpan Timeout);

    /// <summary>
    /// 按登记顺序过一遍护栏
    /// </summary>
    /// <remarks>
    /// 第一个拦下或出错的护栏决定结果，后面的不再执行
    /// </remarks>
    /// <param name="direction">检查的方向：输入或输出</param>
    /// <param name="messages">要检查的消息</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>全部放行为成功；被拦下、护栏出错或抛异常时为对应的错误</returns>
    private async ValueTask<Result> GuardAsync(GuardrailDirection direction, IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken)
    {
        var inspection = new GuardrailInspection { Direction = direction, Messages = messages };
        // 逐个检查，遇到第一个不放行的就结束
        foreach (var guardrail in _guardrails)
        {
            Result<GuardrailVerdict> inspected;
            try
            {
                inspected = await guardrail.InspectAsync(inspection, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // 这个错误会写进响应，护栏又可以自写，异常消息可能带内部地址：reason 只写类型，完整异常只进日志
                LogGuardrailThrew(_logger, guardrail.Name, exception);
                var type = exception.GetType();
                return Error.Unexpected(AIErrors.Unexpected, AIMessages.GuardrailFailed, details: MessageArguments.Of(("guardrail", guardrail.Name), ("reason", type.FullName ?? type.Name)));
            }

            // 护栏自己返回了错误：没能得出结论，按失败处理，不当作放行
            if (!inspected.TryGetValue(out var verdict))
            {
                return Error.Unexpected(AIErrors.Unexpected, AIMessages.GuardrailFailed, details: MessageArguments.Of(("guardrail", guardrail.Name), ("reason", inspected.Error!.Message)));
            }

            // 护栏拦下：把它给出的原因带给调用方
            if (verdict.Blocked)
            {
                return Error.Denied(AIErrors.GuardrailBlocked, AIMessages.GuardrailBlocked, MessageArguments.Of(("guardrail", guardrail.Name), ("reason", verdict.Reason)));
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// 护栏抛出异常
    /// </summary>
    /// <param name="logger">日志</param>
    /// <param name="guardrail">护栏名</param>
    /// <param name="exception">异常</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Guardrail '{Guardrail}' threw while inspecting the messages.")]
    private static partial void LogGuardrailThrew(ILogger logger, string guardrail, Exception exception);
}
