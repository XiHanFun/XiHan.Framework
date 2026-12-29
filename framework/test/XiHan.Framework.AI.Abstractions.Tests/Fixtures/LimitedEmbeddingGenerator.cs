// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.AI;

namespace XiHan.Framework.AI.Abstractions.Tests.Fixtures;

/// <summary>
/// 一次只收有限条输入的嵌入生成器，与有单次上限的厂商同形
/// </summary>
/// <remarks>
/// 输入是数字文本，向量只有一维、就是这个数字，用来核对向量与输入的对应
/// </remarks>
/// <param name="limit">一次最多收几条，超过即抛出</param>
/// <param name="onCall">每次调用收下输入之后、返回之前执行，参数是第几次调用（从 1 起）</param>
internal sealed class LimitedEmbeddingGenerator(int limit, Action<int>? onCall) : IEmbeddingGenerator<string, Embedding<float>>
{
    /// <summary>
    /// 每次调用收到的条数，按先后
    /// </summary>
    public List<int> Calls { get; } = [];

    /// <inheritdoc />
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var inputs = values.ToList();
        Calls.Add(inputs.Count);
        if (inputs.Count > limit)
        {
            throw new InvalidOperationException($"batch size is invalid, it should not be larger than {limit}.");
        }

        onCall?.Invoke(Calls.Count);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(inputs.Select(static input => new Embedding<float>(new[] { float.Parse(input, System.Globalization.CultureInfo.InvariantCulture) }))));
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
