// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions.Conditions;

/// <summary>
/// 条件编译器：按属性登记解析条件值，检查运算符与值种类是否搭配
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public interface IConditionCompiler
{
    /// <summary>
    /// 编译条件集
    /// </summary>
    /// <remarks>
    /// 出错的子句保留在结果里并记入 <see cref="CompiledConditionSet.Errors"/>。<paramref name="options"/> 为 <see langword="null"/> 时取 <see cref="ConditionCompileOptions.Default"/>
    /// </remarks>
    /// <param name="conditions">要编译的条件集</param>
    /// <param name="options">编译选项：时区与额外登记项</param>
    /// <returns>编译后的条件集，可以反复求值</returns>
    CompiledConditionSet Compile(ConditionSet conditions, ConditionCompileOptions? options = null);
}
