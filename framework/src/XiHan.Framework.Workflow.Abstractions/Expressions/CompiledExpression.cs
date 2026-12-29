// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json.Nodes;

namespace XiHan.Framework.Workflow.Abstractions.Expressions;

/// <summary>
/// 编译好的表达式
/// </summary>
/// <remarks>
/// 在一次求值的状态（作用域与累计的工作量）上求值；运行期错误抛 <see cref="ExpressionException"/>
/// </remarks>
/// <param name="run">这次求值的状态：作用域与累计的工作量</param>
/// <returns>求值结果；<see langword="null"/> 是表达式里的 null</returns>
internal delegate JsonNode? CompiledExpression(ExpressionRun run);
