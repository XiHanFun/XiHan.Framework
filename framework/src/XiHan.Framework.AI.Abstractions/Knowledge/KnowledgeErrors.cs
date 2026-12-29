// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// 知识库流水线共用的错误构造与嵌入调用包装
/// </summary>
internal static class KnowledgeErrors
{
    /// <summary>
    /// 一次摄入或检索用的集合
    /// </summary>
    /// <remarks>
    /// 请求指明了就用它；没有指明时按当前调用的租户取 <see cref="KnowledgeOptions.DefaultCollectionFor"/>，派生不出合法的名字（租户 ID 太长）时以校验错误结束（ADR-0210）
    /// </remarks>
    /// <param name="requested">请求指明的集合；没有指明为 <see langword="null"/></param>
    /// <param name="options">知识库选项</param>
    /// <param name="invocation">当前调用的访问器；为 <see langword="null"/> 时按不带租户处理</param>
    /// <returns>集合名；派生不出合法的名字时为校验错误</returns>
    public static Result<string> CollectionFor(string? requested, KnowledgeOptions options, IInvocationAccessor? invocation)
    {
        // 请求点名了集合：以它为准，不再按租户派生
        if (requested is not null)
        {
            return requested;
        }

        // 不在调用内（后台任务直接用）按不带租户处理
        var tenant = invocation is not null && invocation.Current.TryGetValue(out var context) ? context.GetSecurity().Tenant?.Id : null;
        return options.DefaultCollectionFor(tenant).TryGetValue(out var collection)
            ? collection
            : Error.Validation(AIErrors.RequestInvalid, AIMessages.RequestInvalid, MessageArguments.Of(("reason", $"the default collection for tenant '{tenant}' would exceed 64 characters; name the collection explicitly")));
    }

    /// <summary>
    /// 没有 <c>ai.knowledge</c> Provider
    /// </summary>
    /// <returns>知识库不可用的错误</returns>
    public static Error NoStore()
        => Error.Unavailable(AIErrors.KnowledgeUnavailable, AIMessages.KnowledgeUnavailable, MessageArguments.Of(("reason", "no provider for 'ai.knowledge' is configured")));

    /// <summary>
    /// 维度不一致
    /// </summary>
    /// <param name="actual">嵌入得到的维度</param>
    /// <param name="expected">知识库配置的维度</param>
    /// <returns>维度不一致的校验错误</returns>
    public static Error Dimensions(int actual, int expected)
        => Error.Validation(AIErrors.DimensionsMismatch, AIMessages.KnowledgeDimensions, MessageArguments.Of(("actual", actual), ("expected", expected)));

    /// <summary>
    /// 解析嵌入 Provider 并生成嵌入，把传输异常映射成 <see cref="AIErrors.ModelUnavailable"/> / <see cref="AIErrors.ModelTimeout"/>
    /// </summary>
    /// <remarks>
    /// 输入按 <see cref="AIProviderOptions.EmbeddingBatchSize"/> 分批依次调用，一批失败即返回、后面的不再发（ADR-0399）
    /// 一次嵌入批调用一个 Provider 超时令牌（<see cref="AIProviderOptions.Timeout"/>，按注入的时间源计时），超时与取消按令牌归因（RFC-0022「超时与取消」）：
    /// 超时令牌已触发即 <see cref="AIErrors.ModelTimeout"/>，不论调用方是否也取消、生成器是抛出还是正常返回；只有调用方取消时抛出 <see cref="OperationCanceledException"/>
    /// </remarks>
    /// <param name="providers">Provider 目录</param>
    /// <param name="provider">Provider 名（调用方已按请求、知识库配置与目录的默认名取定）</param>
    /// <param name="inputs">输入文本</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="logger">日志（调用失败时记下完整异常）</param>
    /// <param name="cancellationToken">调用方令牌</param>
    /// <returns>与输入一一对应的嵌入；Provider 未配置、调用失败、条数对不上或超时时为对应的错误</returns>
    public static async ValueTask<Result<GeneratedEmbeddings<Embedding<float>>>> EmbedAsync(IAIProviderCatalog providers, string provider, IReadOnlyList<string> inputs, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken)
    {
        var generator = providers.ResolveEmbeddingGenerator(provider);
        // Provider 未配置、种类没有工厂或创建失败：原样返回错误
        if (!generator.TryGetValue(out var embeddings))
        {
            return generator.Error!;
        }

        // 时限取同一个 Provider 的配置：目录解析得出生成器就查得到它，查不到是目录前后不一致，按未配置报告而不是换个缺省时限
        if (!providers.Find(provider).TryGetValue(out var settings))
        {
            return AIProviderCatalog.NotFound(provider);
        }

        var all = new GeneratedEmbeddings<Embedding<float>>(inputs.Count);
        // 厂商限制一次的条数：按 Provider 的批大小依次发，各批的向量按输入次序接起来
        foreach (var batch in inputs.Chunk(settings.EmbeddingBatchSize))
        {
            var generated = await EmbedBatchAsync(embeddings, provider, settings.Timeout, batch, timeProvider, logger, cancellationToken).ConfigureAwait(false);
            // 有一批失败：这次嵌入整个失败，已生成的丢弃，后面的不再发
            if (!generated.TryGetValue(out var vectors))
            {
                return generated.Error!;
            }

            all.AddRange(vectors);
        }

        return all;
    }

    /// <summary>
    /// 生成一批嵌入
    /// </summary>
    /// <param name="embeddings">嵌入生成器</param>
    /// <param name="provider">Provider 名，写进错误与日志</param>
    /// <param name="limit">这一批的时限</param>
    /// <param name="inputs">这一批的输入文本，不超过 Provider 的批大小</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="logger">日志（调用失败时记下完整异常）</param>
    /// <param name="cancellationToken">调用方令牌</param>
    /// <returns>与这一批输入一一对应的嵌入；调用失败、条数对不上或超时时为对应的错误</returns>
    private static async ValueTask<Result<GeneratedEmbeddings<Embedding<float>>>> EmbedBatchAsync(IEmbeddingGenerator<string, Embedding<float>> embeddings, string provider, TimeSpan limit, string[] inputs, TimeProvider timeProvider, ILogger logger, CancellationToken cancellationToken)
    {
        // 时限按批计：块多的文档不会因为批数多而超时
        using var timeout = new ProviderTimeout(limit, timeProvider, cancellationToken);
        GeneratedEmbeddings<Embedding<float>> generated;
        try
        {
            generated = await embeddings.GenerateAsync(inputs, cancellationToken: timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (timeout.IsTimeout(exception))
        {
            // 时限到了：报告模型超时，不按取消抛出
            return Timeout(provider);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 连不上、鉴权失败等：报告模型不可用，完整异常只进日志；调用方自己的取消照常抛出
            return ModelErrors.Unavailable(logger, provider, exception);
        }

        // 生成器接住取消、正常返回的结果可能条数不全：超时令牌已触发即超时，只有调用方取消时抛出取消
        if (timeout.ReturnedAfterTimeout())
        {
            return Timeout(provider);
        }

        // 向量按下标对应输入：条数对不上就不知道哪条是谁的，按模型不可用报告，条数只进日志
        return generated.Count == inputs.Length
            ? generated
            : ModelErrors.Unavailable(logger, provider, new InvalidOperationException($"The embedding generator returned {generated.Count} embeddings for {inputs.Length} inputs."));
    }

    /// <summary>
    /// 嵌入调用超时
    /// </summary>
    /// <param name="provider">Provider 名</param>
    /// <returns>模型超时的错误</returns>
    private static Error Timeout(string provider)
        => new(AIErrors.ModelTimeout, AIMessages.ModelTimeout, MessageArguments.Of(("provider", provider)));
}
