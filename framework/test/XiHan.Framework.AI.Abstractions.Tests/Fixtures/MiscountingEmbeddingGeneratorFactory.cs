// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Tests.Fixtures;

/// <summary>
/// 种类 <c>miscounting</c> 的嵌入工厂：建出的生成器返回的条数不对
/// </summary>
/// <param name="extra">比输入多出的条数，负数表示少</param>
internal sealed class MiscountingEmbeddingGeneratorFactory(int extra) : IEmbeddingGeneratorFactory
{
    /// <summary>
    /// 种类名
    /// </summary>
    public const string KindName = "miscounting";

    /// <inheritdoc />
    public string Kind => KindName;

    /// <inheritdoc />
    public Result<IEmbeddingGenerator<string, Embedding<float>>> Create(AIProviderOptions options)
        => Result.Success<IEmbeddingGenerator<string, Embedding<float>>>(new MiscountingEmbeddingGenerator(extra));
}
