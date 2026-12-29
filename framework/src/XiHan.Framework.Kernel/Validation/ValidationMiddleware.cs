// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Text.Json;
using XiHan.Framework.Kernel.Json;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Validation;

/// <summary>
/// Validate 阶段的内置中间件（RFC-0011）
/// </summary>
/// <remarks>
/// 对带操作描述的调用，先按契约的请求 JSON Schema 校验载荷（<see cref="KernelErrors.SchemaViolation"/>；类型化调用为此把请求编成 JSON，编不成（字符串有孤立的代理项、浮点成员是 NaN 或无穷）即 <see cref="KernelErrors.InvalidOperationPayload"/>，ADR-0320、ADR-0329），再解码并对实现 <see cref="IValidatableObject"/> 的请求执行自校验（<see cref="KernelErrors.RequestInvalid"/>）；不通过即以 VALIDATION 结果结束调用，不进 Handle。解码好的请求记录在上下文，Handle 阶段直接执行。没有操作描述的调用原样透传
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ValidationMiddleware : IPipelineMiddleware
{
    /// <summary>
    /// 空载荷视为空对象，与解码规则一致
    /// </summary>
    private static readonly byte[] _emptyObject = "{}"u8.ToArray();

    /// <summary>
    /// 每个 <see cref="OperationSchema"/> 解析一次的请求 Schema 文档
    /// </summary>
    /// <remarks>
    /// 描述随登记表活到应用结束，弱表让卸载的插件描述可回收
    /// </remarks>
    private readonly ConditionalWeakTable<OperationSchema, JsonDocument> _schemas = [];

    /// <inheritdoc />
    public async ValueTask InvokeAsync(InvocationContext context, PipelineStep nextStep)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(nextStep);
        // 不是操作调用：没有契约可以校验，直接放行
        if (!context.FindOperation().TryGetValue(out var descriptor))
        {
            await nextStep(context).ConfigureAwait(false);
            return;
        }

        // 宿主延迟读取的载荷在这里读：Validate 排在 Authorize 之后，没有认证、没有权限的调用不读请求体（ADR-0176）
        var resolved = await context.ResolveOperationPayloadAsync().ConfigureAwait(false);
        // 载荷读取失败：以这个错误结束调用，不进入下一步
        if (resolved.IsFailure)
        {
            context.SetOutcome(resolved.Error!);
            return;
        }

        var request = context.FindOperationRequest().TryGetValue(out var present) ? present : null;
        // JSON 载荷：原始调用用上下文里的载荷；类型化调用只有对象，描述带 Schema 时按描述的序列化元数据编码一次，只为 Schema 校验，没有 Schema 不经 JSON；
        // 都没有（宿主端点自己绑定、插件代理的类型化调用）就跳过 Schema 校验与解码。分支显式写开：条件表达式会把 null 的 byte[] 转成空的 ReadOnlyMemory（有值），那会被当成 {} 解码
        ReadOnlyMemory<byte>? payload = null;
        if (context.FindOperationPayload().TryGetValue(out var raw))
        {
            payload = raw;
        }
        else if (request is not null && descriptor.RequestInfo is { } info && descriptor.Schema is not null)
        {
            // 类型化调用：把请求对象编码成 JSON，再走同一套 Schema 校验
            try
            {
                // 与写出响应同一种先快后慢的写法：64 层、最里层有值的请求编得出，与原始调用里同样的 64 层读得进一致（ADR-0329、ADR-0342）；
                // 编出的文本不在这里过共同检查，超过 64 层与重复成员由下面 Schema 校验前的同一道检查报出路径
                payload = OperationDescriptor.Write(request, info, checkText: false);
            }
            catch (ArgumentException)
            {
                // 编不成（浮点成员是 NaN 或无穷、字符串被写出器换成 U+FFFD、超过序列化上下文的深度上限）是调用方的输入，
                // 与原始调用里同样的内容一样按载荷不合法拒绝，路径是 $（RFC-0011「校验」，ADR-0320、ADR-0329）
                context.SetOutcome(descriptor.InvalidPayload(JsonPath.Root));
                return;
            }
        }

        // 有载荷也有 Schema：先按契约校验，通过了才解码
        if (payload is { } bytes && descriptor.Schema is { } schema)
        {
            var outcome = ValidateSchema(descriptor, schema, bytes);
            // 有违规：以校验失败结束调用
            if (outcome is not null)
            {
                context.SetOutcome(outcome);
                return;
            }
        }

        // 原始调用在这里解码：载荷不合法与 Schema 违规一样在 Validate 阶段拒绝，Handle 阶段拿到的一定是合法对象
        if (request is null && payload is { } undecoded)
        {
            var decoded = descriptor.DecodeRequest(undecoded);
            // 解不出请求对象：以解码的错误结束调用
            if (!decoded.TryGetValue(out request))
            {
                context.SetOutcome(decoded.Error!);
                return;
            }

            context.SetOperationRequest(request);
        }

        // 请求对象带有自校验：Schema 管不到的规则在这里执行
        if (request is IValidatableObject validatable && SelfValidate(descriptor, validatable, context) is { } invalid)
        {
            context.SetOutcome(invalid);
            return;
        }

        await nextStep(context).ConfigureAwait(false);
    }

    /// <summary>
    /// 按请求 Schema 校验载荷
    /// </summary>
    /// <remarks>
    /// 不是 JSON 返回 <see cref="KernelErrors.InvalidOperationPayload"/>，有违规返回 <see cref="KernelErrors.SchemaViolation"/>，通过返回 <see langword="null"/>
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="schema">操作的 Schema</param>
    /// <param name="payload">请求载荷，JSON 的 UTF-8 字节</param>
    /// <returns>校验失败的错误；通过时为 <see langword="null"/></returns>
    private Error? ValidateSchema(OperationDescriptor descriptor, OperationSchema schema, ReadOnlyMemory<byte> payload)
    {
        // 与解码同一套读取检查：语法错误写 $，重复成员写它的路径（RFC-0011 规则 2，ADR-0236）；通过后解析不会再失败
        var json = payload.IsEmpty ? _emptyObject : payload;
        if (JsonText.FindProblem(json.Span).TryGetValue(out var problem))
        {
            return descriptor.InvalidPayload(problem.Path);
        }

        var instance = JsonDocument.Parse(json);

        using (instance)
        {
            // 同一描述的 Schema 只解析一次；解析失败是登记时就该发现的编程错误，OperationSchema 构造已校验过是 JSON 对象
            var compiled = _schemas.GetValue(schema, static s => JsonDocument.Parse(s.Request));
            var violations = JsonSchemaValidator.Validate(compiled.RootElement, instance.RootElement);
            return violations.Count == 0 ? null : Error.Validation(KernelErrors.SchemaViolation, KernelMessages.SchemaViolation, Details(descriptor.Id, violations));
        }
    }

    /// <summary>
    /// 执行请求对象的自校验
    /// </summary>
    /// <remarks>
    /// 上下文带请求类型名与调用作用域的服务提供器，不经反射
    /// </remarks>
    /// <param name="descriptor">操作描述符</param>
    /// <param name="request">实现了自校验的请求对象</param>
    /// <param name="context">调用上下文</param>
    /// <returns>校验失败的错误；通过时为 <see langword="null"/></returns>
    private static Error? SelfValidate(OperationDescriptor descriptor, IValidatableObject request, InvocationContext context)
    {
        var violations = new List<SchemaViolation>();
        var validation = new ValidationContext(request, descriptor.RequestType.Name, context.Services, items: null);
        // 逐条收集应用给出的校验结果
        foreach (var result in request.Validate(validation))
        {
            // 空结果与成功结果都不是违规
            if (result is null || result == ValidationResult.Success)
            {
                continue;
            }

            // 一条结果可能涉及多个成员：按成员各列一条，没有成员的挂在根上；应用给的文案原样进原因（应用在 Validate 里用 key.L() 即得调用方语言），
            // 没有文案时用内核的兜底键让宿主翻译；成员名是 CLR 属性名，按 camelCase 转成序列化名，让字段级错误与请求 JSON 的键一致
            var hasMessage = !string.IsNullOrWhiteSpace(result.ErrorMessage);
            var reason = hasMessage ? result.ErrorMessage! : "value is invalid";
            var messageKey = hasMessage ? null : KernelMessages.ValidationInvalid;
            var members = result.MemberNames.Where(static m => !string.IsNullOrWhiteSpace(m)).ToList();
            if (members.Count == 0)
            {
                violations.Add(new SchemaViolation("$", reason) { MessageKey = messageKey });
            }

            foreach (var member in members)
            {
                violations.Add(new SchemaViolation($"$.{JsonNamingPolicy.CamelCase.ConvertName(member)}", reason) { MessageKey = messageKey });
            }

            // 违规已达上限，后面的不再收集
            if (violations.Count >= JsonSchemaValidator.MaxViolations)
            {
                break;
            }
        }

        return violations.Count == 0 ? null : Error.Validation(KernelErrors.RequestInvalid, KernelMessages.RequestInvalid, Details(descriptor.Id, violations));
    }

    /// <summary>
    /// 失败结果的细节
    /// </summary>
    /// <remarks>
    /// <c>id</c> 是操作，<c>reason</c> 是第一条违规，<c>violations</c> 是全部的 <c>路径: 原因</c> 文本，<c>errors</c> 是全部违规对象（宿主据此写字段级错误）
    /// </remarks>
    /// <param name="operationId">操作 ID</param>
    /// <param name="violations">违规，至少一条</param>
    /// <returns>错误的细节参数</returns>
    private static IReadOnlyDictionary<string, object?> Details(string operationId, IReadOnlyList<SchemaViolation> violations)
        => MessageArguments.Of(("id", operationId), ("reason", violations[0].ToString()), ("violations", violations.Select(static v => v.ToString()).ToList()), ("errors", violations));
}
