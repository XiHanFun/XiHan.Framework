// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using Microsoft.CodeAnalysis;

namespace XiHan.Framework.Kernel.Generators.Json;

/// <summary>
/// JSON Schema 的根 <c>title</c> 与 <c>$defs</c> 定义名
/// </summary>
/// <remarks>
/// 非泛型取类型名；封闭泛型为 <c>&lt;外层名&gt;Of&lt;实参名&gt;</c>，多个实参以 <c>And</c> 连接、嵌套递归（<c>PageResultOfUserResponse</c>、<c>PageResultOfListOfUserResponse</c>、<c>PairOfStringAndInt32</c>）；数组加 <c>Array</c>，可空值类型加 <c>Nullable</c> 前缀，基元类型用 CLR 名。不同实参的同一泛型因此有不同的名字，OpenAPI 组件、protobuf 消息与前端生成的类型不再串型
/// </remarks>
internal static class SchemaNames
{
    /// <summary>
    /// 类型的 Schema 名
    /// </summary>
    /// <param name="type">要命名的类型</param>
    /// <returns>由类型名拼成的名字，数组加后缀 <c>Array</c>，泛型写成 <c>PageOfUser</c> 这样的形式</returns>
    public static string Of(ITypeSymbol type)
    {
        var builder = new StringBuilder();
        Append(builder, type);
        return builder.ToString();
    }

    /// <summary>
    /// 递归拼接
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
                builder.Append(named.Name).Append("Of");
                // 泛型写成「类型名 + Of + 参数名」，多个参数之间用 And 连接
                for (var index = 0; index < named.TypeArguments.Length; index++)
                {
                    if (index > 0)
                    {
                        builder.Append("And");
                    }

                    Append(builder, named.TypeArguments[index]);
                }

                return;
            default:
                builder.Append(TypeInfoNames.SimpleName(type));
                return;
        }
    }
}
