// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Primitives;

/// <summary>
/// 操作 ID 文法
/// </summary>
/// <remarks>
/// <c>&lt;resource&gt;.&lt;verb&gt;</c>，资源是小写复数名词（连字符分隔），动词小写；见 <c>spec/conventions/operation-ids.md</c>。协议适配器按它推导路由（<c>orders.create</c> → <c>POST /orders</c>）、gRPC 方法与 MCP tool 名
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static partial class OperationId
{
    /// <summary>
    /// 最大长度
    /// </summary>
    public const int MaxLength = 128;

    /// <summary>
    /// 是否合法
    /// </summary>
    /// <param name="id">操作 ID</param>
    /// <returns>合文法且不超长时为真</returns>
    public static bool IsValid([NotNullWhen(true)] string? id)
        => id is not null && id.Length <= MaxLength && Pattern().IsMatch(id);

    /// <summary>
    /// 校验
    /// </summary>
    /// <remarks>
    /// 不合法抛出 <see cref="ArgumentException"/>
    /// </remarks>
    /// <param name="id">操作 ID</param>
    /// <param name="paramName">异常里报告的参数名，由编译器填入</param>
    /// <returns>原样的操作 ID，便于在初始化表达式里使用</returns>
    public static string Validate(string id, [CallerArgumentExpression(nameof(id))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(id, paramName ?? nameof(id));
        return IsValid(id)
            ? id
            : throw new ArgumentException($"Operation ID '{id}' is not valid; expected '<resource>.<verb>' such as 'orders.create'.", paramName ?? nameof(id));
    }

    /// <summary>
    /// 资源段（<c>orders.create</c> → <c>orders</c>）
    /// </summary>
    /// <param name="id">操作 ID，不合法时抛出</param>
    /// <returns>资源段</returns>
    public static string ResourceOf(string id)
    {
        Validate(id);
        return id[..id.IndexOf('.', StringComparison.Ordinal)];
    }

    /// <summary>
    /// 动词段（<c>orders.create</c> → <c>create</c>）
    /// </summary>
    /// <param name="id">操作 ID，不合法时抛出</param>
    /// <returns>动词段</returns>
    public static string VerbOf(string id)
    {
        Validate(id);
        return id[(id.IndexOf('.', StringComparison.Ordinal) + 1)..];
    }

    /// <summary>
    /// 操作 ID 文法
    /// </summary>
    /// <remarks>
    /// 资源与动词都是小写字母开头、连字符分隔的小写字母数字段，中间一个点
    /// </remarks>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*\\.[a-z][a-z0-9]*(-[a-z0-9]+)*\\z")]
    private static partial Regex Pattern();
}
