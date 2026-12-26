// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Tests.Fixtures;

/// <summary>
/// 种类 <c>limited</c> 的嵌入工厂：交出同一个有单次上限的生成器
/// </summary>
/// <param name="generator">交出的生成器，用例据它核对每次调用</param>
internal sealed class LimitedEmbeddingGeneratorFactory(LimitedEmbeddingGenerator generator) : IEmbeddingGeneratorFactory
{
    /// <summary>
    /// 种类名
    /// </summary>
    public const string KindName = "limited";

    /// <inheritdoc />
    public string Kind => KindName;

    /// <inheritdoc />
    public Result<IEmbeddingGenerator<string, Embedding<float>>> Create(AIProviderOptions options)
        => Result.Success<IEmbeddingGenerator<string, Embedding<float>>>(generator);
}
