// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.Abstractions.Knowledge;

/// <summary>
/// <see cref="IKnowledgeRetriever"/> 的实现（单例）
/// </summary>
/// <remarks>
/// 查询文本的嵌入受嵌入 Provider 的超时令牌约束（RFC-0022「超时与取消」）
/// </remarks>
internal sealed class KnowledgeRetriever : IKnowledgeRetriever
{
    /// <summary>
    /// 选项
    /// </summary>
    private readonly KnowledgeOptions _options;

    /// <summary>
    /// Provider 目录
    /// </summary>
    private readonly IAIProviderCatalog _providers;

    /// <summary>
    /// 时间源
    /// </summary>
    /// <remarks>
    /// 嵌入 Provider 的超时令牌按它计时
    /// </remarks>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// 存储（没有 Provider 时为空）
    /// </summary>
    private readonly IKnowledgeStore? _store;

    /// <summary>
    /// 日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 当前调用：请求没有指明集合时据它的租户选集合
    /// </summary>
    private readonly IInvocationAccessor? _invocation;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="options">AI 子系统选项，只用其中的知识库部分</param>
    /// <param name="providers">Provider 目录</param>
    /// <param name="timeProvider">时间源</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="store">知识库存储；没有 <c>ai.knowledge</c> Provider 时为 <see langword="null"/>，检索返回错误</param>
    /// <param name="invocation">当前调用的访问器；为 <see langword="null"/> 时按不带租户处理</param>
    public KnowledgeRetriever(AIOptions options, IAIProviderCatalog providers, TimeProvider timeProvider, ILoggerFactory loggerFactory, IKnowledgeStore? store = null, IInvocationAccessor? invocation = null)
    {
        _invocation = invocation;
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger<KnowledgeRetriever>();
        _options = options.Knowledge;
        _providers = providers ?? throw new ArgumentNullException(nameof(providers));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _store = store;
    }

    /// <inheritdoc />
    public async ValueTask<Result<IReadOnlyList<RetrievedChunk>>> RetrieveAsync(KnowledgeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        // 第一步：先排除没法检索的情况，问题是空白或没有存储都不必调用模型
        if (string.IsNullOrWhiteSpace(query.Text))
        {
            return Error.Validation(AIErrors.RequestInvalid, AIMessages.RequestInvalid, MessageArguments.Of(("reason", "the query text is empty")));
        }

        // 没有知识库 Provider：没有地方可查
        if (_store is null)
        {
            return KnowledgeErrors.NoStore();
        }

        // 请求 → 知识库配置 → 目录的默认嵌入名；默认名问目录而不是读 AI 配置，应用替换的目录有自己的默认名
        var provider = query.Provider ?? _options.EmbeddingProvider ?? _providers.DefaultEmbeddingProvider;
        if (provider is null)
        {
            return AIProviderCatalog.DefaultEmbeddingMissing();
        }

        // 第二步：把问题转成向量
        var generated = await KnowledgeErrors.EmbedAsync(_providers, provider, [query.Text], _timeProvider, _logger, cancellationToken).ConfigureAwait(false);
        // 嵌入失败原样返回；Provider 一个向量也没给时按模型不可用报告
        if (!generated.TryGetValue(out var vectors) || vectors.Count == 0)
        {
            return generated.Error ?? Error.Unavailable(AIErrors.ModelUnavailable, AIMessages.ModelUnavailable, MessageArguments.Of(("provider", provider), ("reason", "the provider returned no embedding")));
        }

        var vector = vectors[0].Vector;
        // 问题向量的维度与知识库不一致：没法与库里的向量比较
        if (vector.Length != _options.Dimensions)
        {
            return KnowledgeErrors.Dimensions(vector.Length, _options.Dimensions);
        }

        // 第三步：定下条数、过滤与集合，交给存储检索
        // 最低得分交给存储：原生支持得分阈值的后端在服务端过滤，不合格的块不必传回来
        var search = new KnowledgeSearch(vector, query.Top ?? _options.Top) { Filter = query.Filter, MinScore = query.MinScore };
        var collection = KnowledgeErrors.CollectionFor(query.Collection, _options, _invocation);
        if (!collection.TryGetValue(out var name))
        {
            return collection.Error!;
        }

        return await _store.SearchAsync(name, search, cancellationToken).ConfigureAwait(false);
    }
}
