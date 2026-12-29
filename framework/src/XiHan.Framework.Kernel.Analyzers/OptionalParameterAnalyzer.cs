// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace XiHan.Framework.Kernel.Analyzers;

/// <summary>
/// XH0008：生效级别为 Stable 的公开方法、构造与索引器不得声明可选参数
/// </summary>
/// <remarks>
/// 默认值编译进调用方，以后加参数或改默认值都破坏二进制兼容（RFC-0001「可选参数」，ADR-0157）：一个可选值用重载，多个收进选项记录。
/// 只约束 Stable：Preview 与 Experimental 可以在小版本破坏，升 Stable 时这条规则随之生效。
/// 重写与接口实现照原声明，不在这里报告；面向源码使用的工具链包（程序集名以 <c>.Testing</c> 或 <c>.Conformance</c> 结尾）例外
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class OptionalParameterAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(Rules.StableOptionalParameter);

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            // 只检查框架正式包；测试与一致性工具包面向源码使用，重新编译即可，不受二进制兼容约束
            if (!Rules.IsFrameworkPackage(start.Options) || IsToolingPackage(start.Compilation.AssemblyName))
            {
                return;
            }

            var attribute = start.Compilation.GetTypeByMetadataName(Rules.ApiLevelAttributeName);
            // 编译里没有 [ApiLevel]：没有级别可言，不检查
            if (attribute is null)
            {
                return;
            }

            start.RegisterSymbolAction(symbolContext => Analyze(symbolContext, attribute), SymbolKind.Method, SymbolKind.Property);
        });
    }

    /// <summary>
    /// 检查一个方法或索引器
    /// </summary>
    /// <param name="context">符号的分析上下文</param>
    /// <param name="attribute"><c>[ApiLevel]</c> 特性的类型符号</param>
    private static void Analyze(SymbolAnalysisContext context, INamedTypeSymbol attribute)
    {
        var symbol = context.Symbol;
        // 普通方法、构造函数、运算符与索引器才有可以省略的参数
        var parameters = symbol switch
        {
            IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.Constructor or MethodKind.UserDefinedOperator or MethodKind.Conversion } method => method.Parameters,
            IPropertySymbol { IsIndexer: true } indexer => indexer.Parameters,
            _ => ImmutableArray<IParameterSymbol>.Empty,
        };
        // 没有参数、编译器生成、使用者看不到，或签名由基类与接口决定的不检查
        if (parameters.IsEmpty || symbol.IsImplicitlyDeclared || !IsVisible(symbol) || IsInherited(symbol))
        {
            return;
        }

        // 0 即 Stable：只有 Stable 承诺了二进制兼容
        if (EffectiveStability(symbol, attribute) != 0)
        {
            return;
        }

        foreach (var parameter in parameters)
        {
            // 调用方信息参数的值由编译器在调用处填写，默认值只是占位，不算可选参数
            if (parameter.HasExplicitDefaultValue && !IsCallerInfo(parameter) && FirstSourceLocation(parameter) is { } location)
            {
                context.ReportDiagnostic(Diagnostic.Create(Rules.StableOptionalParameter, location, symbol.ToDisplayString(Rules.DisplayFormat), parameter.Name));
            }
        }
    }

    /// <summary>
    /// 是否为调用方信息参数
    /// </summary>
    /// <remarks>
    /// <c>CallerArgumentExpression</c>、<c>CallerMemberName</c>、<c>CallerFilePath</c>、<c>CallerLineNumber</c>
    /// </remarks>
    /// <param name="parameter">要判断的参数</param>
    /// <returns>带有调用方信息特性时为真</returns>
    private static bool IsCallerInfo(IParameterSymbol parameter)
    {
        foreach (var data in parameter.GetAttributes())
        {
            // 命名空间与特性名都对上才算，避免同名的自定义特性混进来
            if (data.AttributeClass is { ContainingNamespace: { } ns } attribute
                && ns.ToDisplayString() == "System.Runtime.CompilerServices"
                && attribute.Name is "CallerArgumentExpressionAttribute" or "CallerMemberNameAttribute" or "CallerFilePathAttribute" or "CallerLineNumberAttribute")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 是否为面向源码使用的工具链包
    /// </summary>
    /// <param name="assemblyName">程序集名；编译没有名字时为 <see langword="null"/></param>
    /// <returns>是测试或一致性工具包时为真</returns>
    private static bool IsToolingPackage(string? assemblyName)
        => assemblyName is not null
            && (assemblyName.EndsWith(".Testing", System.StringComparison.Ordinal) || assemblyName.EndsWith(".Conformance", System.StringComparison.Ordinal));

    /// <summary>
    /// 是否为重写或接口实现
    /// </summary>
    /// <remarks>
    /// 签名由被重写或被实现的声明决定，可选参数照原声明（含 BCL 与第三方接口）
    /// </remarks>
    /// <param name="symbol">方法或索引器</param>
    /// <returns>签名不由自己决定时为真</returns>
    private static bool IsInherited(ISymbol symbol)
    {
        // 重写基类成员
        if (symbol.IsOverride)
        {
            return true;
        }

        // 显式实现接口
        switch (symbol)
        {
            case IMethodSymbol { ExplicitInterfaceImplementations.Length: > 0 }:
            case IPropertySymbol { ExplicitInterfaceImplementations.Length: > 0 }:
                return true;
        }

        // 没有所在类型，谈不上实现接口
        if (symbol.ContainingType is not { } container)
        {
            return false;
        }

        // 隐式实现接口：在全部接口里找同名成员，看它的实现是不是本成员
        foreach (var implemented in container.AllInterfaces)
        {
            foreach (var member in implemented.GetMembers(symbol.Name))
            {
                if (SymbolEqualityComparer.Default.Equals(container.FindImplementationForInterfaceMember(member), symbol))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// 生效级别
    /// </summary>
    /// <remarks>
    /// 自身没有标注时逐层取包含类型的标注；一路都没有返回 <see langword="null"/>
    /// </remarks>
    /// <param name="symbol">要判断的符号</param>
    /// <param name="attribute"><c>[ApiLevel]</c> 特性的类型符号</param>
    /// <returns>级别的整数值</returns>
    private static int? EffectiveStability(ISymbol symbol, INamedTypeSymbol attribute)
    {
        // 从自身开始逐层向外找，到命名空间为止
        for (var current = symbol; current is not null && current.Kind != SymbolKind.Namespace; current = current.ContainingSymbol)
        {
            foreach (var data in current.GetAttributes())
            {
                // 第一个构造参数就是级别，离得最近的标注生效
                if (SymbolEqualityComparer.Default.Equals(data.AttributeClass, attribute)
                    && data.ConstructorArguments.Length > 0
                    && data.ConstructorArguments[0].Value is int level)
                {
                    return level;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 使用者看得到的成员
    /// </summary>
    /// <remarks>
    /// public、protected 或 protected internal，且所在类型有效公开
    /// </remarks>
    /// <param name="symbol">要判断的符号</param>
    /// <returns>程序集之外能用到时为真</returns>
    private static bool IsVisible(ISymbol symbol)
        => symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal
            && symbol.ContainingType is { } container
            && Rules.IsEffectivelyPublic(container);

    /// <summary>
    /// 第一个源码位置
    /// </summary>
    /// <param name="symbol">要定位的符号</param>
    /// <returns>源码位置；只存在于元数据里时为 <see langword="null"/></returns>
    private static Location? FirstSourceLocation(ISymbol symbol)
    {
        foreach (var location in symbol.Locations)
        {
            if (location.IsInSource)
            {
                return location;
            }
        }

        return null;
    }
}
