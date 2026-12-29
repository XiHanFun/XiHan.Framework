// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.AI;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Providers;

/// <summary>
/// 按 Provider 配置创建 <see cref="IEmbeddingGenerator{TInput, TEmbedding}"/> 的工厂
/// </summary>
/// <remarks>
/// <c>ai.embedding@1</c> 的 Provider 契约。以 <c>AddAIEmbeddingGeneratorFactory&lt;T&gt;()</c> 登记
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public interface IEmbeddingGeneratorFactory
{
    /// <summary>
    /// 匹配 <see cref="AIProviderOptions.Kind"/> 的种类（小写）
    /// </summary>
    string Kind { get; }

    /// <summary>
    /// 创建生成器
    /// </summary>
    /// <remarks>
    /// 配置缺必填项 → <see cref="AIErrors.RequestInvalid"/>
    /// </remarks>
    /// <param name="options">Provider 选项</param>
    /// <returns>新建的嵌入生成器；配置缺必填项时为对应的错误</returns>
    Result<IEmbeddingGenerator<string, Embedding<float>>> Create(AIProviderOptions options);
}
