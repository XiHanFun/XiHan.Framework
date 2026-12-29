// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.CodeAnalysis;

namespace XiHan.Framework.Kernel.Generators.Json;

/// <summary>
/// 序列化上下文里类型信息属性的默认名
/// </summary>
/// <remarks>
/// 即 System.Text.Json 源生成器为 <c>[JsonSerializable(typeof(T))]</c> 生成的 <c>Default.&lt;属性&gt;</c> 的名字
/// 简单类型用 CLR 名（<c>Int32</c>、<c>String</c>），泛型为类型名加各实参名（<c>ListOrderResponse</c>），数组加 <c>Array</c>，可空值类型加 <c>Nullable</c> 前缀
/// </remarks>
internal static class TypeInfoNames
{
    /// <summary>
    /// 推导默认属性名
    /// </summary>
    /// <param name="type">登记的类型</param>
    /// <returns>推导出的属性名，如 <c>ListString</c>、<c>UserArray</c></returns>
    public static string DefaultPropertyName(ITypeSymbol type)
    {
        var builder = new StringBuilder();
        Append(builder, type);
        return builder.ToString();
    }

    /// <summary>
    /// 递归拼接类型名
    /// </summary>
    /// <param name="builder">输出</param>
    /// <param name="type">当前要拼接的类型</param>
    private static void Append(StringBuilder builder, ITypeSymbol type)
    {
        // 数组、可空值类型与泛型逐层展开，其余直接写名字
        switch (type)
        {
            case IArrayTypeSymbol array:
                Append(builder, array.ElementType);
                builder.Append("Array");
                return;
            case INamedTypeSymbol { IsGenericType: true } named when named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T:
                builder.Append("Nullable");
                Append(builder, named.TypeArguments[0]);
                return;
            case INamedTypeSymbol { IsGenericType: true } named:
                builder.Append(named.Name);
                // 泛型参数紧接在类型名后面，没有连接词
                foreach (var argument in named.TypeArguments)
                {
                    Append(builder, argument);
                }

                return;
            default:
                builder.Append(SimpleName(type));
                return;
        }
    }

    /// <summary>
    /// 非泛型、非数组类型的名字：基元类型用 CLR 名（<c>Int32</c>、<c>String</c>），其余取类型名
    /// </summary>
    /// <param name="type">非泛型、非数组的类型</param>
    /// <returns>类型的简短名字，不含命名空间</returns>
    public static string SimpleName(ITypeSymbol type) => type.SpecialType switch
    {
        SpecialType.System_Boolean => "Boolean",
        SpecialType.System_Byte => "Byte",
        SpecialType.System_SByte => "SByte",
        SpecialType.System_Int16 => "Int16",
        SpecialType.System_UInt16 => "UInt16",
        SpecialType.System_Int32 => "Int32",
        SpecialType.System_UInt32 => "UInt32",
        SpecialType.System_Int64 => "Int64",
        SpecialType.System_UInt64 => "UInt64",
        SpecialType.System_Single => "Single",
        SpecialType.System_Double => "Double",
        SpecialType.System_Decimal => "Decimal",
        SpecialType.System_Char => "Char",
        SpecialType.System_String => "String",
        SpecialType.System_Object => "Object",
        _ => type.Name,
    };
}
