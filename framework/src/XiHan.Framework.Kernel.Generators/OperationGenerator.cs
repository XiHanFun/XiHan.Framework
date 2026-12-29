// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using XiHan.Framework.Kernel.Generators.Json;

namespace XiHan.Framework.Kernel.Generators;

/// <summary>
/// 从 <c>[Operation]</c> 类生成登记代码与 JSON Schema
/// </summary>
/// <remarks>
/// 输出 <c>GeneratedOperations</c> 静态类，含每个操作的 <c>Add&lt;类名&gt;</c> 与登记全部操作的 <c>AddGeneratedOperations</c>
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class OperationGenerator : IIncrementalGenerator
{
    /// <summary>
    /// <c>OperationAttribute</c> 的全名
    /// </summary>
    private const string OperationAttributeName = "XiHan.Framework.Kernel.Operations.OperationAttribute";

    /// <summary>
    /// <c>OperationDefaultsAttribute</c> 的元数据名
    /// </summary>
    private const string OperationDefaultsAttributeName = "XiHan.Framework.Kernel.Operations.OperationDefaultsAttribute";

    /// <summary>
    /// <c>Expose.All</c> 的数值：Http | Grpc | Mcp | CommandLine | Ai
    /// </summary>
    /// <remarks>
    /// 内核把 <c>All</c> 冻结为这五个协议（ADR-0136），所以这里的值不会再变
    /// </remarks>
    private const int ExposeAll = 31;

    /// <summary>
    /// <c>Expose.Http</c> 的数值
    /// </summary>
    private const int ExposeHttp = 1;

    /// <summary>
    /// <c>Expose</c> 的各个协议位与成员名，按位从低到高
    /// </summary>
    private static readonly (int Bit, string Name)[] _exposeMembers = [(ExposeHttp, "Http"), (2, "Grpc"), (4, "Mcp"), (8, "CommandLine"), (16, "Ai")];

    /// <summary>
    /// <c>Stability</c> 的成员名，下标即数值
    /// </summary>
    private static readonly string[] _stabilityMembers = ["Stable", "Preview", "Experimental", "Internal", "Deprecated"];

    /// <summary>
    /// <c>IOperation&lt;,&gt;</c> 的元数据名
    /// </summary>
    private const string OperationInterfaceName = "XiHan.Framework.Kernel.Operations.IOperation`2";

    /// <summary>
    /// 操作 ID 文法，与原语层 <c>OperationId</c> 一致
    /// </summary>
    /// <remarks>
    /// 结尾用 <c>\z</c> 而不是 <c>$</c>：<c>$</c> 会放过结尾的一个换行，生成器放行、运行期的 <c>OperationId</c> 才拒绝
    /// </remarks>
    private static readonly Regex _operationId = new("^[a-z][a-z0-9]*(-[a-z0-9]+)*\\.[a-z][a-z0-9]*(-[a-z0-9]+)*\\z", RegexOptions.Compiled);

    /// <summary>
    /// 声明的 HTTP 路由，与内核 <c>OperationContract.HttpRoute</c> 赋值时的核对一致
    /// </summary>
    /// <remarks>
    /// <c>/template</c> 或 <c>METHOD /template</c>，方法不区分大小写
    /// </remarks>
    private static readonly Regex _httpRoute = new("^((GET|POST|PUT|PATCH|DELETE) )?/", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var operations = context.SyntaxProvider.ForAttributeWithMetadataName(
            OperationAttributeName,
            static (node, _) => node is ClassDeclarationSyntax,
            static (syntaxContext, _) => (Symbol: (INamedTypeSymbol)syntaxContext.TargetSymbol, Attribute: syntaxContext.Attributes[0]));

        var rootNamespace = context.AnalyzerConfigOptionsProvider.Select(static (provider, _) =>
            provider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var value) && !string.IsNullOrWhiteSpace(value) ? value : null);

        var input = operations.Collect().Combine(context.CompilationProvider).Combine(rootNamespace);
        context.RegisterSourceOutput(input, static (productionContext, data) => Emit(productionContext, data.Left.Left, data.Left.Right, data.Right));
    }

    /// <summary>
    /// 校验每个操作、解析序列化上下文并输出源文件
    /// </summary>
    /// <param name="context">源生成上下文，用来报诊断与添加源文件</param>
    /// <param name="candidates">标了 <c>[Operation]</c> 的类与它们的特性</param>
    /// <param name="compilation">当前编译</param>
    /// <param name="rootNamespace">项目的根命名空间；没有配置时为 <see langword="null"/>，改用程序集名</param>
    private static void Emit(SourceProductionContext context, ImmutableArray<(INamedTypeSymbol Symbol, AttributeData Attribute)> candidates, Compilation compilation, string? rootNamespace)
    {
        // 项目里没有标 [Operation] 的类：不生成任何文件
        if (candidates.IsDefaultOrEmpty)
        {
            return;
        }

        // 第一步：准备共用的输入，包括操作接口的符号、项目里的序列化上下文与程序集级缺省暴露协议
        var operationInterface = compilation.GetTypeByMetadataName(OperationInterfaceName);
        var contexts = JsonContextModel.Collect(compilation);
        var defaultExpose = AssemblyDefaultExpose(compilation);
        // 第二步：按类型名排序后逐个校验，保证生成结果与声明顺序无关
        var models = new List<OperationModel>();
        foreach (var (symbol, attribute) in candidates.OrderBy(static c => c.Symbol.ToDisplayString(), StringComparer.Ordinal))
        {
            var model = CreateModel(context, symbol, attribute, operationInterface, contexts, defaultExpose);
            // 校验没通过的已经报过诊断，跳过它，其他操作照常生成
            if (model is not null)
            {
                models.Add(model);
            }
        }

        // 没有一个操作通过校验：不生成文件
        if (models.Count == 0)
        {
            return;
        }

        // 第三步：为每个操作生成请求与响应的 JSON Schema
        foreach (var model in models)
        {
            // Schema 在渲染之前生成：生成途中发现的 System.Text.Json 不支持的字典键要报到操作上，一个操作每种键类型报一次
            var request = new JsonSchemaBuilder(model.RequestContext!);
            model.RequestSchema = request.Build(model.RequestType);
            var response = new JsonSchemaBuilder(model.ResponseContext!);
            model.ResponseSchema = response.Build(model.ResponseType);
            var location = model.OperationType.Locations.FirstOrDefault() ?? Location.None;
            foreach (var key in request.UnsupportedKeys.Concat(response.UnsupportedKeys).Distinct<ITypeSymbol>(SymbolEqualityComparer.Default))
            {
                context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.UnsupportedDictionaryKey, location, key.ToDisplayString(), model.Id));
            }
        }

        // 第四步：渲染登记代码并加入编译
        var ns = Sanitize(rootNamespace ?? compilation.AssemblyName ?? "Generated");
        context.AddSource("GeneratedOperations.g.cs", SourceText.From(Render(ns, models), Encoding.UTF8));
    }

    /// <summary>
    /// 程序集级缺省暴露协议
    /// </summary>
    /// <remarks>
    /// <c>[assembly: OperationDefaults(Expose = ...)]</c> 的值；没有该特性（或没写 <c>Expose</c>）时为 <see langword="null"/>
    /// </remarks>
    /// <param name="compilation">当前编译</param>
    /// <returns><c>Expose</c> 的整数值；没有声明程序集缺省时为 <see langword="null"/></returns>
    private static int? AssemblyDefaultExpose(Compilation compilation)
    {
        // 按符号比对特性，与 IOperation<,> 的解析一致；没有引用内核时编译里没有这个特性，也就没有程序集缺省
        var defaults = compilation.GetTypeByMetadataName(OperationDefaultsAttributeName);
        if (defaults is null)
        {
            return null;
        }

        // 在程序集特性里找 OperationDefaults，它最多出现一次
        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, defaults))
            {
                continue;
            }

            // 写了特性却没写 Expose：等于声明"缺省就是 All"，同样视为有程序集缺省
            var expose = attribute.NamedArguments.FirstOrDefault(static a => a.Key == "Expose").Value.Value;
            return expose is int value ? value : ExposeAll;
        }

        return null;
    }

    /// <summary>
    /// 读取特性与接口、解析上下文
    /// </summary>
    /// <remarks>
    /// 有问题的操作报诊断并跳过。没写 <c>Expose</c> 的操作取程序集缺省 <paramref name="defaultExpose"/>，再没有就是全部协议
    /// </remarks>
    /// <param name="context">源生成上下文，用来报诊断</param>
    /// <param name="symbol">标了 <c>[Operation]</c> 的类</param>
    /// <param name="attribute">类上的 <c>[Operation]</c> 特性</param>
    /// <param name="operationInterface"><c>IOperation&lt;,&gt;</c> 的符号；编译里没有时为 <see langword="null"/></param>
    /// <param name="contexts">项目里的全部序列化上下文</param>
    /// <param name="defaultExpose">程序集级缺省暴露协议的整数值；没有声明时为 <see langword="null"/></param>
    /// <returns>校验通过的操作模型；有错误时为 <see langword="null"/>，原因已作为诊断报告</returns>
    private static OperationModel? CreateModel(SourceProductionContext context, INamedTypeSymbol symbol, AttributeData attribute, INamedTypeSymbol? operationInterface, List<JsonContextModel> contexts, int? defaultExpose)
    {
        var location = symbol.Locations.FirstOrDefault() ?? Location.None;
        var id = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
        // 第一关：ID 必须符合 resource.verb 文法
        if (id is null || !_operationId.IsMatch(id))
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.InvalidOperationId, location, id ?? string.Empty, symbol.Name));
            return null;
        }

        // 第二关：类必须实现 IOperation<TRequest, TResponse>，请求与响应类型从接口的类型参数取得
        var implemented = operationInterface is null
            ? null
            : symbol.AllInterfaces.FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, operationInterface));
        if (implemented is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.MissingOperationInterface, location, symbol.Name));
            return null;
        }

        // 读出特性上的可选项，没写的保持缺省值
        var stability = 0;
        int? explicitExpose = null;
        string? policy = null;
        string? permission = null;
        var readOnly = false;
        var stepUpMaxAge = 0;
        string? httpRoute = null;
        foreach (var argument in attribute.NamedArguments)
        {
            switch (argument.Key)
            {
                case "Stability" when argument.Value.Value is int s:
                    stability = s;
                    break;
                case "Expose" when argument.Value.Value is int e:
                    explicitExpose = e;
                    break;
                case "Policy":
                    policy = argument.Value.Value as string;
                    break;
                case "Permission":
                    permission = argument.Value.Value as string;
                    break;
                case "ReadOnly" when argument.Value.Value is bool r:
                    readOnly = r;
                    break;
                case "StepUpMaxAge" when argument.Value.Value is int m:
                    stepUpMaxAge = m;
                    break;
                case "HttpRoute":
                    httpRoute = argument.Value.Value as string;
                    break;
            }
        }

        // 第三关：核对各选项的取值，把运行期才会抛出的错误提前报出来
        // 写操作的动词不能声明只读：契约构造会在运行期抛出，这里提前到编译期
        var verb = id.Substring(id.IndexOf('.') + 1);
        if (readOnly && verb is "create" or "update" or "delete")
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.ReadOnlyOnWriteVerb, location, id, verb));
            return null;
        }

        // 有效期为负的契约在运行期构造时抛出，这里提前到编译期；0 是特性的缺省，表示没有要求
        if (stepUpMaxAge < 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.NegativeStepUpMaxAge, location, id, stepUpMaxAge));
            return null;
        }

        // 写法不对的路由在运行期构造契约时抛出，这里提前到编译期
        if (httpRoute is not null && !_httpRoute.IsMatch(httpRoute))
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.InvalidHttpRoute, location, id, httpRoute));
            return null;
        }

        // 既没写 Expose 也没有程序集缺省：只给警告提醒会暴露到全部协议，操作照常生成
        if (explicitExpose is null && defaultExpose is null)
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.ImplicitExposeAll, location, id));
        }

        // 暴露协议的取值顺序：操作自己写的、程序集缺省、全部协议
        var expose = explicitExpose ?? defaultExpose ?? ExposeAll;
        // 声明了 HTTP 路由却没有暴露到 HTTP：两处声明矛盾
        if (httpRoute is not null && (expose & ExposeHttp) == 0)
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.HttpRouteWithoutHttp, location, id));
            return null;
        }

        // 第四关：请求与响应类型都要在某个序列化上下文里登记过，否则生成的代码没有类型信息可用
        var model = new OperationModel(symbol, id, stability, expose, policy, permission, readOnly, stepUpMaxAge, httpRoute, implemented.TypeArguments[0], implemented.TypeArguments[1]);
        if (!Resolve(contexts, model.RequestType, out var requestContext, out var requestProperty))
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.MissingJsonTypeInfo, location, model.RequestType.ToDisplayString(), id));
            return null;
        }

        if (!Resolve(contexts, model.ResponseType, out var responseContext, out var responseProperty))
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.MissingJsonTypeInfo, location, model.ResponseType.ToDisplayString(), id));
            return null;
        }

        model.RequestContext = requestContext;
        model.RequestProperty = requestProperty;
        model.ResponseContext = responseContext;
        model.ResponseProperty = responseProperty;
        return model;
    }

    /// <summary>
    /// 在全部上下文里找登记了该类型的那个
    /// </summary>
    /// <param name="contexts">项目里的全部序列化上下文</param>
    /// <param name="type">请求或响应类型</param>
    /// <param name="found">登记了该类型的上下文；没找到时为 <see langword="null"/></param>
    /// <param name="property">该类型在上下文 <c>Default</c> 上的属性名；没找到时为 <see langword="null"/></param>
    /// <returns>找到为真</returns>
    private static bool Resolve(List<JsonContextModel> contexts, ITypeSymbol type, out JsonContextModel? found, out string? property)
    {
        // 多个上下文都登记了同一类型时取第一个
        foreach (var candidate in contexts)
        {
            if (candidate.TryGetPropertyName(type, out var name))
            {
                found = candidate;
                property = name;
                return true;
            }
        }

        found = null;
        property = null;
        return false;
    }

    /// <summary>
    /// 渲染源文件
    /// </summary>
    /// <param name="ns">生成代码的命名空间</param>
    /// <param name="models">校验通过且已生成 Schema 的操作</param>
    /// <returns>完整的 C# 源文件文本</returns>
    private static string Render(string ns, List<OperationModel> models)
    {
        // 文件头、命名空间与静态类的开头
        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("// 由 XiHan.Framework.Kernel.Generators 从 [Operation] 生成：操作登记代码与请求/响应 JSON Schema。");
        builder.AppendLine("#nullable enable");
        builder.AppendLine();
        builder.Append("namespace ").Append(ns).AppendLine(";");
        builder.AppendLine();
        builder.AppendLine("/// <summary>");
        builder.AppendLine("/// 本程序集全部 <c>[Operation]</c> 的登记入口与 Schema。");
        builder.AppendLine("/// </summary>");
        builder.AppendLine("[global::System.CodeDom.Compiler.GeneratedCode(\"XiHan.Framework.Kernel.Generators\", \"5.0\")]");
        builder.AppendLine("[global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]");
        // 只在特性所在的程序集里调用：不进入调用方程序集的公开面（ADR-0136）
        builder.AppendLine("internal static class GeneratedOperations");
        builder.AppendLine("{");

        var methodNames = new List<string>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        // 每个操作一个 Add<类名> 扩展方法，内容是带契约、类型信息与 Schema 的 AddOperation 调用
        foreach (var model in models)
        {
            var methodName = "Add" + model.OperationType.Name;
            var index = 2;
            // 不同命名空间下的同名类会撞方法名：从 2 开始加序号
            while (!usedNames.Add(methodName))
            {
                methodName = "Add" + model.OperationType.Name + index++;
            }

            methodNames.Add(methodName);

            builder.AppendLine("    /// <summary>");
            builder.Append("    /// 登记操作 <c>").Append(model.Id).Append("</c>（").Append(model.OperationType.Name).AppendLine("）。");
            builder.AppendLine("    /// </summary>");
            builder.Append("    public static global::XiHan.Framework.Kernel.Hosting.FeatureContext ").Append(methodName).AppendLine("(this global::XiHan.Framework.Kernel.Hosting.FeatureContext context)");
            builder.Append("        => context.AddOperation<").Append(Display(model.OperationType)).Append(", ").Append(Display(model.RequestType)).Append(", ").Append(Display(model.ResponseType)).AppendLine(">(");
            builder.Append("            ").Append(ContractExpression(model)).AppendLine(",");
            builder.Append("            ").Append(Display(model.RequestContext!.Type)).Append(".Default.").Append(Identifier(model.RequestProperty!)).AppendLine(",");
            builder.Append("            ").Append(Display(model.ResponseContext!.Type)).Append(".Default.").Append(Identifier(model.ResponseProperty!)).AppendLine(",");
            builder.Append("            new global::XiHan.Framework.Kernel.Operations.OperationSchema(").Append(Literal(model.RequestSchema!)).Append(", ").Append(Literal(model.ResponseSchema!)).AppendLine("));");
            builder.AppendLine();
        }

        // 最后是登记全部操作的入口，依次调用上面生成的方法
        builder.AppendLine("    /// <summary>");
        builder.AppendLine("    /// 登记本程序集的全部操作。");
        builder.AppendLine("    /// </summary>");
        builder.AppendLine("    public static global::XiHan.Framework.Kernel.Hosting.FeatureContext AddGeneratedOperations(this global::XiHan.Framework.Kernel.Hosting.FeatureContext context)");
        builder.AppendLine("    {");
        foreach (var methodName in methodNames)
        {
            builder.Append("        context.").Append(methodName).AppendLine("();");
        }

        builder.AppendLine("        return context;");
        builder.AppendLine("    }");
        builder.AppendLine("}");
        return builder.ToString();
    }

    /// <summary>
    /// 契约的构造表达式
    /// </summary>
    /// <remarks>
    /// 构造函数只收 ID，其余字段写成初始化器且只写非缺省值：契约以后加字段只加 <c>init</c> 属性，已生成的代码照常运行（ADR-0136）
    /// </remarks>
    /// <param name="model">操作模型</param>
    /// <returns><c>new OperationContract("…")</c> 表达式，有非缺省字段时带初始化器</returns>
    private static string ContractExpression(OperationModel model)
    {
        // 逐个字段判断：取缺省值的不写，其余加进初始化器
        var members = new List<string>();
        if (model.Stability != 0)
        {
            members.Add("Stability = " + StabilityExpression(model.Stability));
        }

        if (model.Expose != ExposeAll)
        {
            members.Add("Expose = " + ExposeExpression(model.Expose));
        }

        if (model.Policy is not null)
        {
            members.Add("Policy = " + Literal(model.Policy));
        }

        if (model.Permission is not null)
        {
            members.Add("Permission = " + Literal(model.Permission));
        }

        if (model.ReadOnly)
        {
            members.Add("IsReadOnly = true");
        }

        if (model.StepUpMaxAge > 0)
        {
            members.Add("StepUpMaxAge = " + model.StepUpMaxAge.ToString(CultureInfo.InvariantCulture));
        }

        if (model.HttpRoute is not null)
        {
            members.Add("HttpRoute = " + Literal(model.HttpRoute));
        }

        // 没有任何非缺省字段时只写构造函数调用
        var construction = "new global::XiHan.Framework.Kernel.Operations.OperationContract(" + Literal(model.Id) + ")";
        return members.Count == 0 ? construction : construction + " { " + string.Join(", ", members) + " }";
    }

    /// <summary>
    /// 稳定性的符号表达式
    /// </summary>
    /// <remarks>
    /// 认识的值写成员名；不认识的值（新生成器配旧内核时不会出现，留作兜底）写成强转
    /// </remarks>
    /// <param name="value">稳定性的整数值</param>
    /// <returns>可直接写进生成代码的表达式</returns>
    private static string StabilityExpression(int value)
        => value >= 0 && value < _stabilityMembers.Length
            ? "global::XiHan.Framework.Primitives.Stability." + _stabilityMembers[value]
            : "(global::XiHan.Framework.Primitives.Stability)" + value;

    /// <summary>
    /// 暴露协议的符号表达式
    /// </summary>
    /// <remarks>
    /// 全部五个协议写 <c>All</c>，没有写 <c>None</c>，其余按位写成成员名的按位或；认识不了的位写成强转
    /// </remarks>
    /// <param name="value">暴露协议的整数值</param>
    /// <returns>可直接写进生成代码的表达式</returns>
    private static string ExposeExpression(int value)
    {
        const string Prefix = "global::XiHan.Framework.Kernel.Operations.Expose.";
        // 没有暴露到任何协议
        if (value == 0)
        {
            return Prefix + "None";
        }

        // 五个协议全部暴露，写成 All 更易读
        if (value == ExposeAll)
        {
            return Prefix + "All";
        }

        // 逐位拆出认识的协议，剩下的位单独处理
        var known = _exposeMembers.Where(member => (value & member.Bit) == member.Bit).Select(static member => Prefix + member.Name).ToList();
        var rest = value & ~ExposeAll;
        // 有不认识的位：保留数值，不丢掉声明
        if (rest != 0)
        {
            known.Add("(global::XiHan.Framework.Kernel.Operations.Expose)" + rest);
        }

        return string.Join(" | ", known);
    }

    /// <summary>
    /// 带 <c>global::</c> 的完整类型名
    /// </summary>
    /// <remarks>
    /// 在完整格式上追加可空标注：保留关键字转义（<c>@event</c>）与特殊类型关键字（<c>int</c>、<c>string</c>），整体替换杂项选项会把转义丢掉，命名空间或类型名是关键字时生成的代码编不过
    /// </remarks>
    /// <param name="type">要写进生成代码的类型</param>
    /// <returns>可直接写进生成代码的类型名</returns>
    private static string Display(ITypeSymbol type)
        => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

    /// <summary>
    /// 作为标识符写出的名字，C# 关键字加 <c>@</c>
    /// </summary>
    /// <remarks>
    /// 序列化上下文的属性名来自类型名或 <c>TypeInfoPropertyName</c>，可能正好是关键字（<c>@class</c> 类型的属性名是 <c>class</c>）
    /// </remarks>
    /// <param name="name">上下文 <c>Default</c> 上的属性名或命名空间的一段</param>
    /// <returns>可用作标识符的名字</returns>
    private static string Identifier(string name) => SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name;

    /// <summary>
    /// C# 字符串字面量（逐字字符串，双写引号）
    /// </summary>
    /// <param name="value">原始文本</param>
    /// <returns>带引号的逐字字符串</returns>
    private static string Literal(string value) => "@\"" + value.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// 把根命名空间整理成合法的命名空间名
    /// </summary>
    /// <remarks>
    /// 去掉不能出现在标识符里的字符，数字开头或空段补 <c>_</c>，C# 关键字段加 <c>@</c>（<c>Demo.event</c> → <c>Demo.@event</c>）
    /// </remarks>
    /// <param name="value">根命名空间或程序集名</param>
    /// <returns>合法的命名空间名</returns>
    private static string Sanitize(string value)
    {
        var parts = value.Split('.').Select(static part =>
        {
            var cleaned = new string(part.Where(static c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            return cleaned.Length == 0 || char.IsDigit(cleaned[0]) ? "_" + cleaned : Identifier(cleaned);
        });
        return string.Join(".", parts);
    }
}
