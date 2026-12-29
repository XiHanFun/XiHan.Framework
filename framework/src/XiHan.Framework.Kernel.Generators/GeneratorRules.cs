// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.CodeAnalysis;

namespace XiHan.Framework.Kernel.Generators;

/// <summary>
/// 生成器的诊断描述
/// </summary>
internal static class GeneratorRules
{
    /// <summary>
    /// 诊断类别
    /// </summary>
    public const string Category = "XiHan";

    /// <summary>
    /// 帮助链接
    /// </summary>
    private const string HelpLink = "https://github.com/XiHanFun/XiHan.Framework/blob/dev/framework/src/XiHan.Framework.Kernel.Generators/README.md";

    /// <summary>
    /// XHG001：标注 <c>[Operation]</c> 的类没有实现 <c>IOperation&lt;TRequest, TResponse&gt;</c>
    /// </summary>
    public static readonly DiagnosticDescriptor MissingOperationInterface = new(
        "XHG001",
        "Operation class must implement IOperation<TRequest, TResponse>",
        "Class '{0}' is annotated with [Operation] but does not implement IOperation<TRequest, TResponse>",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG002：请求或响应类型没有被任何 <c>JsonSerializerContext</c> 登记
    /// </summary>
    public static readonly DiagnosticDescriptor MissingJsonTypeInfo = new(
        "XHG002",
        "Operation request and response types must be registered in a JsonSerializerContext",
        "Type '{0}' used by operation '{1}' is not registered with [JsonSerializable] in any JsonSerializerContext of this project",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG003：操作 ID 不符合文法
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidOperationId = new(
        "XHG003",
        "Operation ID must follow the operation-id grammar",
        "Operation ID '{0}' on class '{1}' is not valid; expected '<resource>.<verb>' such as 'orders.create'",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG004
    /// </summary>
    /// <remarks>
    /// 操作没写 <c>Expose</c>，程序集也没有 <c>[assembly: OperationDefaults]</c>，于是暴露给全部协议。缺省关闭：想强制每个操作写明协议的应用以<c>dotnet_diagnostic.XHG004.severity = error</c> 打开，或声明程序集缺省
    /// </remarks>
    public static readonly DiagnosticDescriptor ImplicitExposeAll = new(
        "XHG004",
        "Operation is exposed on every protocol by default",
        "Operation '{0}' does not set Expose and the assembly has no [assembly: OperationDefaults(Expose = ...)], so it is exposed on every protocol; set Expose explicitly or declare an assembly default",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: false,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG005：<c>create</c> / <c>update</c> / <c>delete</c> 动词的操作声明了 <c>ReadOnly</c>
    /// </summary>
    public static readonly DiagnosticDescriptor ReadOnlyOnWriteVerb = new(
        "XHG005",
        "Write verbs cannot be declared read-only",
        "Operation '{0}' declares ReadOnly = true, but the '{1}' verb changes state",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG006：字典的键类型 System.Text.Json 不支持
    /// </summary>
    /// <remarks>
    /// 运行期序列化与反序列化都抛出 <c>NotSupportedException</c>。键类型自带 <c>[JsonConverter]</c> 或上下文登记了转换器时不报（转换器可能实现了属性名的读写）；Schema 照写为对象
    /// </remarks>
    public static readonly DiagnosticDescriptor UnsupportedDictionaryKey = new(
        "XHG006",
        "Dictionary key type is not supported by System.Text.Json",
        "Dictionary key type '{0}' used by operation '{1}' is not supported by System.Text.Json and fails at run time; use a string, number, bool, enum, Guid or date and time key, or give the key type a [JsonConverter] that reads and writes property names",
        Category,
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG007：<c>StepUpMaxAge</c> 是负数
    /// </summary>
    /// <remarks>
    /// 二次验证的有效期是正的秒数，0 是缺省、表示没有要求（RFC-0008「二次验证」，ADR-0365）
    /// </remarks>
    public static readonly DiagnosticDescriptor NegativeStepUpMaxAge = new(
        "XHG007",
        "StepUpMaxAge must not be negative",
        "Operation '{0}' declares StepUpMaxAge = {1}; use a positive number of seconds, or 0 for no step-up requirement",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG008：<c>HttpRoute</c> 的写法不对
    /// </summary>
    /// <remarks>
    /// 只认 <c>/template</c> 与 <c>METHOD /template</c>，与契约赋值时的核对一致（ADR-0388）；模板本身由 ASP.NET Core 解析
    /// </remarks>
    public static readonly DiagnosticDescriptor InvalidHttpRoute = new(
        "XHG008",
        "HttpRoute must be a route template",
        "Operation '{0}' declares HttpRoute = '{1}'; use '/template' or 'METHOD /template' with GET, POST, PUT, PATCH or DELETE",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);

    /// <summary>
    /// XHG009：声明了 <c>HttpRoute</c> 的操作没有暴露给 HTTP
    /// </summary>
    /// <remarks>
    /// 路由永远不会生效；暴露的协议取操作自己的 <c>Expose</c>，没写时取程序集缺省（ADR-0388）
    /// </remarks>
    public static readonly DiagnosticDescriptor HttpRouteWithoutHttp = new(
        "XHG009",
        "HttpRoute requires an operation exposed to HTTP",
        "Operation '{0}' declares HttpRoute but is not exposed to HTTP; add Expose.Http or remove HttpRoute",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        helpLinkUri: HelpLink);
}
