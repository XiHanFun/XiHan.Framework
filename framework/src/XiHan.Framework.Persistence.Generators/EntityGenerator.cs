// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace XiHan.Framework.Persistence.Generators;

/// <summary>
/// 从实现 <c>IEntity&lt;TKey&gt;</c> 的实体类生成 <c>GeneratedEntities</c>
/// </summary>
/// <remarks>
/// 实体类含 <c>record</c>（<c>record class</c>）；值类型（<c>struct</c>、<c>record struct</c>）不能作仓储的实体，报 XHP004 错误、不登记，不静默跳过。生成仓储登记 <c>AddGeneratedRepositories</c>、引用了 EF Core 时的实体登记 <c>ApplyGeneratedEntities</c>，以及每个软删除 / 多租户实体的 <c>&lt;实体&gt;Filters</c> 规约（<c>NotDeleted</c>、<c>ForTenant</c>、<c>ActiveFor</c>）
/// </remarks>
[Generator(LanguageNames.CSharp)]
public sealed class EntityGenerator : IIncrementalGenerator
{
    /// <summary>
    /// <c>IEntity&lt;TKey&gt;</c> 的元数据名
    /// </summary>
    private const string EntityInterfaceName = "XiHan.Framework.Domain.Entities.IEntity`1";

    /// <summary>
    /// <c>IEntity&lt;TKey&gt;</c> 原始定义的显示名，供语法阶段快速筛选
    /// </summary>
    private const string EntityInterfaceDisplay = "XiHan.Framework.Domain.Entities.IEntity<TKey>";

    /// <summary>
    /// <c>ISoftDeletable</c> 的元数据名
    /// </summary>
    private const string SoftDeletableName = "XiHan.Framework.Domain.Entities.ISoftDeletable";

    /// <summary>
    /// <c>IMultiTenant</c> 的元数据名
    /// </summary>
    private const string MultiTenantName = "XiHan.Framework.Domain.Entities.IMultiTenant";

    /// <summary>
    /// EF Core <c>ModelBuilder</c> 的元数据名
    /// </summary>
    /// <remarks>
    /// 存在时生成实体登记
    /// </remarks>
    private const string ModelBuilderName = "Microsoft.EntityFrameworkCore.ModelBuilder";

    /// <summary>
    /// 持久化 EF Core Provider 的约定扩展
    /// </summary>
    /// <remarks>
    /// 存在时在实体登记后应用约定
    /// </remarks>
    private const string ConventionsName = "XiHan.Framework.Persistence.EntityFrameworkCore.ModelBuilderExtensions";

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var entities = context.SyntaxProvider.CreateSyntaxProvider(
                // 类、record（含 record struct）与结构都进来：值类型在 CreateModel 里报诊断，不在这里悄悄漏掉
                static (node, _) => node is ClassDeclarationSyntax or RecordDeclarationSyntax or StructDeclarationSyntax
                    && ((TypeDeclarationSyntax)node) is { BaseList: not null } declaration
                    && !declaration.Modifiers.Any(SyntaxKind.AbstractKeyword)
                    && !declaration.Modifiers.Any(SyntaxKind.StaticKeyword),
                static (syntaxContext, token) => syntaxContext.SemanticModel.GetDeclaredSymbol((TypeDeclarationSyntax)syntaxContext.Node, token))
            .Where(static symbol => symbol is not null && ImplementsEntity(symbol))
            .Select(static (symbol, _) => symbol!);

        var rootNamespace = context.AnalyzerConfigOptionsProvider.Select(static (provider, _) =>
            provider.GlobalOptions.TryGetValue("build_property.RootNamespace", out var value) && !string.IsNullOrWhiteSpace(value) ? value : null);

        var input = entities.Collect().Combine(context.CompilationProvider).Combine(rootNamespace);
        context.RegisterSourceOutput(input, static (productionContext, data) => Emit(productionContext, data.Left.Left, data.Left.Right, data.Right));
    }

    /// <summary>
    /// 类是否（直接或经 <c>IAggregateRoot&lt;TKey&gt;</c>）实现了 <c>IEntity&lt;TKey&gt;</c>
    /// </summary>
    /// <param name="symbol">候选的类</param>
    /// <returns>是实体为真</returns>
    private static bool ImplementsEntity(INamedTypeSymbol symbol)
    {
        foreach (var implemented in symbol.AllInterfaces)
        {
            if (implemented.IsGenericType && implemented.OriginalDefinition.ToDisplayString() == EntityInterfaceDisplay)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 校验每个实体并输出源文件
    /// </summary>
    /// <param name="context">源文件输出与诊断上报的上下文</param>
    /// <param name="candidates">实现了实体接口的类</param>
    /// <param name="compilation">当前编译，用来查引用了哪些类型</param>
    /// <param name="rootNamespace">项目的根命名空间；没有配置时为 <see langword="null"/>，改用程序集名</param>
    private static void Emit(SourceProductionContext context, ImmutableArray<INamedTypeSymbol> candidates, Compilation compilation, string? rootNamespace)
    {
        // 第一步：确认引用了实体接口，并查出软删除与多租户接口
        var entityInterface = compilation.GetTypeByMetadataName(EntityInterfaceName);
        // 没有引用实体接口或没有实体：不生成任何文件
        if (entityInterface is null || candidates.IsDefaultOrEmpty)
        {
            return;
        }

        var softDeletable = compilation.GetTypeByMetadataName(SoftDeletableName);
        var multiTenant = compilation.GetTypeByMetadataName(MultiTenantName);
        var models = new List<EntityModel>();
        // partial 类的每个声明都会命中一次，按显示名去重
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // 第二步：按名字排序逐个校验，输出顺序稳定，重复编译得到同样的源文件
        foreach (var symbol in candidates.OrderBy(static c => c.ToDisplayString(), StringComparer.Ordinal))
        {
            // 同一个类已经处理过：跳过
            if (!seen.Add(symbol.ToDisplayString()))
            {
                continue;
            }

            var model = CreateModel(context, symbol, entityInterface, softDeletable, multiTenant, compilation);
            // 有问题的实体已经报过诊断，不进入生成清单
            if (model is not null)
            {
                models.Add(model);
            }
        }

        // 没有一个可用的实体：不生成文件
        if (models.Count == 0)
        {
            return;
        }

        // 第三步：看引用了哪些包，没有引用 EF Core 就不生成依赖它的方法
        var hasModelBuilder = compilation.GetTypeByMetadataName(ModelBuilderName) is not null;
        var hasConventions = hasModelBuilder && compilation.GetTypeByMetadataName(ConventionsName) is not null;
        var ns = Sanitize(rootNamespace ?? compilation.AssemblyName ?? "Generated");
        context.AddSource("GeneratedEntities.g.cs", SourceText.From(Render(ns, models, hasModelBuilder, hasConventions), Encoding.UTF8));
    }

    /// <summary>
    /// 解析键类型与协议
    /// </summary>
    /// <remarks>
    /// 有问题的实体报诊断并跳过
    /// </remarks>
    /// <param name="context">诊断上报的上下文</param>
    /// <param name="symbol">实体类</param>
    /// <param name="entityInterface">开放泛型的实体接口</param>
    /// <param name="softDeletable">软删除接口；没有引用时为 <see langword="null"/></param>
    /// <param name="multiTenant">多租户接口；没有引用时为 <see langword="null"/></param>
    /// <param name="compilation">当前编译，用来查重名类型</param>
    /// <returns>待生成的实体；有问题时为 <see langword="null"/>，原因已作为诊断报出</returns>
    private static EntityModel? CreateModel(SourceProductionContext context, INamedTypeSymbol symbol, INamedTypeSymbol entityInterface, INamedTypeSymbol? softDeletable, INamedTypeSymbol? multiTenant, Compilation compilation)
    {
        var location = symbol.Locations.FirstOrDefault() ?? Location.None;
        // 仓储要求实体是引用类型（IRepository<TEntity, TKey> 的 class 约束）：值类型登记了也编译不过
        if (symbol.IsValueType)
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.ValueTypeEntity, location, symbol.Name));
            return null;
        }

        // 收集它实现的全部实体接口的键类型，相同的只算一次
        var keys = new List<ITypeSymbol>();
        foreach (var implemented in symbol.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(implemented.OriginalDefinition, entityInterface)
                && !keys.Any(k => SymbolEqualityComparer.Default.Equals(k, implemented.TypeArguments[0])))
            {
                keys.Add(implemented.TypeArguments[0]);
            }
        }

        // 实现了多个键类型不同的实体接口：不知道仓储该用哪个键
        if (keys.Count != 1)
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.AmbiguousKey, location, symbol.Name));
            return null;
        }

        // 嵌套类型或不够可见的类型：生成的代码在别处引用不到它
        if (symbol.ContainingType is not null || symbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal))
        {
            context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.InaccessibleEntity, location, symbol.Name));
            return null;
        }

        // 实现了软删除或多租户才有过滤规约可生成
        var isSoftDeletable = softDeletable is not null && symbol.AllInterfaces.Contains(softDeletable, SymbolEqualityComparer.Default);
        var isMultiTenant = multiTenant is not null && symbol.AllInterfaces.Contains(multiTenant, SymbolEqualityComparer.Default);
        var generateFilters = isSoftDeletable || isMultiTenant;
        if (generateFilters)
        {
            // 过滤规约类与实体同命名空间：已有同名类型时不生成并提示，不让生成代码制造编译错误
            var filtersName = symbol.Name + "Filters";
            var qualified = symbol.ContainingNamespace.IsGlobalNamespace ? filtersName : symbol.ContainingNamespace.ToDisplayString() + "." + filtersName;
            if (compilation.GetTypeByMetadataName(qualified) is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(GeneratorRules.FilterNameConflict, location, symbol.Name, qualified));
                generateFilters = false;
            }
        }

        return new EntityModel(symbol, keys[0], isSoftDeletable, isMultiTenant, generateFilters);
    }

    /// <summary>
    /// 渲染源文件
    /// </summary>
    /// <param name="ns">生成的登记类所在的命名空间</param>
    /// <param name="models">通过校验的实体</param>
    /// <param name="hasModelBuilder">引用了 EF Core 为真，才生成模型登记方法</param>
    /// <param name="hasConventions">引用了本框架的 EF Core 约定为真，才在模型登记里应用约定</param>
    /// <returns>完整的源文件文本</returns>
    private static string Render(string ns, List<EntityModel> models, bool hasModelBuilder, bool hasConventions)
    {
        // 第一段：文件头与登记类的开头
        var builder = new StringBuilder();
        builder.AppendLine("// <auto-generated/>");
        builder.AppendLine("// 由 XiHan.Framework.Persistence.Generators 从实现 IEntity<TKey> 的实体类生成：仓储登记、EF Core 实体登记与软删除 / 租户过滤规约。");
        builder.AppendLine("#nullable enable");
        builder.AppendLine();
        builder.Append("namespace ").AppendLine(ns);
        builder.AppendLine("{");
        builder.AppendLine("    /// <summary>");
        builder.AppendLine("    /// 本程序集全部实体的登记入口。");
        builder.AppendLine("    /// </summary>");
        builder.AppendLine("    [global::System.CodeDom.Compiler.GeneratedCode(\"XiHan.Framework.Persistence.Generators\", \"5.0\")]");
        builder.AppendLine("    [global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]");
        builder.AppendLine("    public static class GeneratedEntities");
        builder.AppendLine("    {");
        builder.AppendLine("        /// <summary>");
        builder.Append("        /// 登记本程序集全部实体的仓储（").Append(models.Count).AppendLine(" 个）。");
        builder.AppendLine("        /// </summary>");
        builder.AppendLine("        public static global::Microsoft.Extensions.DependencyInjection.IServiceCollection AddGeneratedRepositories(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services)");
        builder.AppendLine("        {");
        // 第二段：每个实体一行仓储登记
        foreach (var model in models)
        {
            builder.Append("            global::XiHan.Framework.Persistence.Abstractions.Repositories.RepositoryServiceCollectionExtensions.AddRepository<").Append(Display(model.Type)).Append(", ").Append(Display(model.KeyType)).AppendLine(">(services);");
        }

        builder.AppendLine("            return services;");
        builder.AppendLine("        }");

        // 第三段：引用了 EF Core 才生成模型登记方法
        if (hasModelBuilder)
        {
            builder.AppendLine();
            builder.AppendLine("        /// <summary>");
            builder.AppendLine(hasConventions ? "        /// 把本程序集全部实体登记进 EF Core 模型，并应用持久化约定。" : "        /// 把本程序集全部实体登记进 EF Core 模型。");
            builder.AppendLine("        /// </summary>");
            // 会应用约定时列出每一条：租户过滤改变查询结果，时刻的存储格式影响已有的库，调用方要能在提示里看到
            if (hasConventions)
            {
                builder.AppendLine("        /// <remarks>");
                builder.AppendLine("        /// 约定见 <see cref=\"global::XiHan.Framework.Persistence.EntityFrameworkCore.ModelBuilderExtensions.ApplyPersistenceConventions\"/>：并发戳为并发令牌；租户与软删除标记建索引，<c>[EntityIndex]</c> 声明的索引照建，软删除实体的唯一索引按 Provider 加条件；多租户实体加查询过滤器，在工作单元里只查到它所属租户的行；SQLite 上的时刻存成 UTC ticks 整数。表名、列名与值转换要在调用之前配置。");
                builder.AppendLine("        /// </remarks>");
            }

            // 约定要按 DbContext 的 Provider 写软删除实体部分唯一索引的条件，所以引用了约定包时多收一个 Database
            builder.AppendLine(hasConventions
                ? "        public static global::Microsoft.EntityFrameworkCore.ModelBuilder ApplyGeneratedEntities(this global::Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder, global::Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade database)"
                : "        public static global::Microsoft.EntityFrameworkCore.ModelBuilder ApplyGeneratedEntities(this global::Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)");
            builder.AppendLine("        {");
            foreach (var model in models)
            {
                builder.Append("            modelBuilder.Entity<").Append(Display(model.Type)).AppendLine(">();");
            }

            builder.AppendLine(hasConventions
                ? "            return global::XiHan.Framework.Persistence.EntityFrameworkCore.ModelBuilderExtensions.ApplyPersistenceConventions(modelBuilder, database);"
                : "            return modelBuilder;");
            builder.AppendLine("        }");
        }

        builder.AppendLine("    }");
        builder.AppendLine("}");

        // 第四段：为需要的实体各生成一个过滤规约类
        foreach (var model in models.Where(static m => m.GenerateFilters))
        {
            RenderFilters(builder, model);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 渲染一个实体的过滤规约类，放在实体的命名空间里，可访问性与实体一致
    /// </summary>
    /// <param name="builder">输出</param>
    /// <param name="model">要渲染的实体</param>
    private static void RenderFilters(StringBuilder builder, EntityModel model)
    {
        var type = Display(model.Type);
        var specification = "global::XiHan.Framework.Domain.Specifications.Specification<" + type + ">";
        var accessibility = model.Type.DeclaredAccessibility == Accessibility.Public ? "public" : "internal";
        var global = model.Type.ContainingNamespace.IsGlobalNamespace;
        var indent = global ? string.Empty : "    ";
        builder.AppendLine();
        // 实体在全局命名空间时不写命名空间声明，也少缩进一层
        if (!global)
        {
            builder.Append("namespace ").AppendLine(NamespaceName(model.Type.ContainingNamespace));
            builder.AppendLine("{");
        }

        builder.Append(indent).AppendLine("/// <summary>");
        builder.Append(indent).Append("/// <see cref=\"").Append(type).AppendLine("\"/> 的软删除与租户过滤规约，可直接传给 <c>EntityQuery&lt;T&gt;.Where</c>。");
        builder.Append(indent).AppendLine("/// </summary>");
        builder.Append(indent).AppendLine("[global::System.CodeDom.Compiler.GeneratedCode(\"XiHan.Framework.Persistence.Generators\", \"5.0\")]");
        builder.Append(indent).AppendLine("[global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]");
        builder.Append(indent).Append(accessibility).Append(" static class ").AppendLine(model.FiltersName);
        builder.Append(indent).AppendLine("{");
        // 支持软删除：生成「未软删除」规约
        if (model.IsSoftDeletable)
        {
            builder.Append(indent).AppendLine("    /// <summary>");
            builder.Append(indent).AppendLine("    /// 未软删除。");
            builder.Append(indent).AppendLine("    /// </summary>");
            builder.Append(indent).Append("    public static ").Append(specification).Append(" NotDeleted { get; } = new ").Append(specification).AppendLine("(static entity => !entity.IsDeleted);");
        }

        // 多租户：生成「属于指定租户」规约
        if (model.IsMultiTenant)
        {
            // 前面已经有一个成员：用空行隔开
            if (model.IsSoftDeletable)
            {
                builder.AppendLine();
            }

            builder.Append(indent).AppendLine("    /// <summary>");
            builder.Append(indent).AppendLine("    /// 属于指定租户。");
            builder.Append(indent).AppendLine("    /// </summary>");
            builder.Append(indent).Append("    public static ").Append(specification).Append(" ForTenant(string tenantId) => new ").Append(specification).AppendLine("(entity => entity.TenantId == tenantId);");
        }

        // 两个协议都实现：再生成一个合并的规约
        if (model.IsSoftDeletable && model.IsMultiTenant)
        {
            builder.AppendLine();
            builder.Append(indent).AppendLine("    /// <summary>");
            builder.Append(indent).AppendLine("    /// 未软删除且属于指定租户。");
            builder.Append(indent).AppendLine("    /// </summary>");
            builder.Append(indent).Append("    public static ").Append(specification).AppendLine(" ActiveFor(string tenantId) => NotDeleted.And(ForTenant(tenantId));");
        }

        builder.Append(indent).AppendLine("}");
        // 前面写了命名空间声明才需要收尾的括号
        if (!global)
        {
            builder.AppendLine("}");
        }
    }

    /// <summary>
    /// 带 <c>global::</c> 的完整类型名
    /// </summary>
    /// <remarks>
    /// 特殊类型仍用关键字（<c>int</c>、<c>string</c>）
    /// </remarks>
    /// <param name="type">类型</param>
    /// <returns>可以直接写进生成代码的类型名，带可空标注</returns>
    private static string Display(ITypeSymbol type)
        => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier));

    /// <summary>
    /// 命名空间声明里的名字
    /// </summary>
    /// <remarks>
    /// 不带 <c>global::</c>，关键字段加 <c>@</c>（<c>Demo.@event</c>）；默认显示格式不转义关键字，生成的命名空间声明会编不过
    /// </remarks>
    /// <param name="ns">命名空间</param>
    /// <returns>可以直接写进命名空间声明的名字</returns>
    private static string NamespaceName(INamespaceSymbol ns)
        => ns.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted));

    /// <summary>
    /// 把根命名空间整理成合法的命名空间名
    /// </summary>
    /// <remarks>
    /// 去掉不能出现在标识符里的字符，数字开头或空段补 <c>_</c>，C# 关键字段加 <c>@</c>（<c>Demo.event</c> → <c>Demo.@event</c>）
    /// </remarks>
    /// <param name="value">原始的命名空间名</param>
    /// <returns>合法的命名空间名</returns>
    private static string Sanitize(string value)
    {
        // 按点分段，逐段去掉非法字符
        var parts = value.Split('.').Select(static part =>
        {
            var cleaned = new string(part.Where(static c => char.IsLetterOrDigit(c) || c == '_').ToArray());
            // 清理后为空或以数字开头：补下划线才是合法标识符
            if (cleaned.Length == 0 || char.IsDigit(cleaned[0]))
            {
                return "_" + cleaned;
            }

            return SyntaxFacts.GetKeywordKind(cleaned) == SyntaxKind.None ? cleaned : "@" + cleaned;
        });
        return string.Join(".", parts);
    }
}
