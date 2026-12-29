// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Conformance.Embeddings;

/// <summary>
/// 确定性的词袋哈希嵌入
/// </summary>
/// <remarks>
/// 每个词按 SHA-256 落到一个维度（正负号由哈希决定），向量归一化；词重叠越多余弦相似度越高。只用于测试与一致性套件
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class HashingEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    /// <summary>
    /// 默认维度
    /// </summary>
    public const int DefaultDimensions = 64;

    /// <summary>
    /// 分词用的分隔符
    /// </summary>
    private static readonly char[] _separators = [' ', '\n', '\r', '\t', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']', '"', '\''];

    /// <summary>
    /// 维度
    /// </summary>
    private readonly int _dimensions;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="dimensions">向量维度，至少为 1</param>
    public HashingEmbeddingGenerator(int dimensions = DefaultDimensions)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(dimensions, 1);
        _dimensions = dimensions;
    }

    /// <summary>
    /// 已生成的次数（供测试断言缓存与批量）
    /// </summary>
    public int Calls { get; private set; }

    /// <summary>
    /// 一段文本的向量
    /// </summary>
    /// <param name="text">文本</param>
    /// <returns>归一化后的向量；文本里没有词时为全零</returns>
    public float[] Embed(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var vector = new float[_dimensions];
        // 转小写后按分隔符拆词，重复的词会累加
        foreach (var token in text.ToLowerInvariant().Split(_separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
            // 哈希前 4 字节定维度，第 5 字节的最低位定正负：同一个词总落在同一处
            var index = (int)(BitConverter.ToUInt32(hash, 0) % (uint)_dimensions);
            vector[index] += (hash[4] & 1) == 0 ? 1f : -1f;
        }

        var norm = MathF.Sqrt(vector.Sum(static v => v * v));
        // 归一化成单位长度；没有词时保持全零，避免除以零
        if (norm > 0)
        {
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] /= norm;
            }
        }

        return vector;
    }

    /// <inheritdoc />
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        Calls++;
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(value => new Embedding<float>(Embed(value)))));
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceKey is null && serviceType?.IsInstanceOfType(this) == true ? this : null;

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
