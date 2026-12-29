// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Values;

namespace XiHan.Framework.Workflow.Abstractions.Expressions;

/// <summary>
/// 表达式求值的作用域
/// </summary>
/// <remarks>
/// 实例变量加临时值（输出映射里的 <c>outputs</c> 等），以及 <c>now()</c> 用的时钟。临时值优先于同名变量；名字区分大小写
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class ExpressionScope
{
    /// <summary>
    /// 变量
    /// </summary>
    private readonly JsonObject _variables;

    /// <summary>
    /// 临时值
    /// </summary>
    private readonly Dictionary<string, JsonNode?> _extras = new(StringComparer.Ordinal);

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="variables">实例变量，直接引用，不拷贝</param>
    /// <param name="clock">时钟</param>
    public ExpressionScope(JsonObject variables, TimeProvider clock)
    {
        _variables = variables ?? throw new ArgumentNullException(nameof(variables));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
    }

    /// <summary>
    /// 当前时刻（UTC）
    /// </summary>
    public DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>
    /// 加一个临时值（覆盖同名变量）
    /// </summary>
    /// <remarks>
    /// 返回自身便于链式调用
    /// </remarks>
    /// <param name="name">根名字，不能为空或只有空白</param>
    /// <param name="value">值；可以为 <see langword="null"/></param>
    /// <returns>本作用域</returns>
    public ExpressionScope With(string name, JsonNode? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _extras[name] = value;
        return this;
    }

    /// <summary>
    /// 解析根名字
    /// </summary>
    /// <remarks>
    /// 先临时值，再变量；都没有返回 <see langword="false"/>。名字区分大小写，变量对象本身不区分大小写时也一样
    /// </remarks>
    /// <param name="name">根名字</param>
    /// <param name="value">找到的值，可以是 <see langword="null"/>；没找到为 <see langword="null"/></param>
    /// <returns>找到为真</returns>
    public bool TryResolve(string name, out JsonNode? value)
    {
        ArgumentNullException.ThrowIfNull(name);
        // 临时值盖住同名的变量
        if (_extras.TryGetValue(name, out value))
        {
            return true;
        }

        return WorkflowValues.TryMember(_variables, name, out value);
    }
}
