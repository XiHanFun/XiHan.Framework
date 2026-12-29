// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.AI;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.OpenAI;

/// <summary>
/// <c>Kind = openai</c> 的嵌入生成器工厂
/// </summary>
/// <remarks>
/// <c>OpenAIClient.GetEmbeddingClient(EmbeddingModel).AsIEmbeddingGenerator(EmbeddingDimensions)</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class OpenAIEmbeddingGeneratorFactory : IEmbeddingGeneratorFactory
{
    /// <summary>
    /// 客户端工厂
    /// </summary>
    private readonly OpenAIClientFactory _clients;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="httpClients">HttpClient 工厂；为 <see langword="null"/> 时走 SDK 自己的传输</param>
    public OpenAIEmbeddingGeneratorFactory(IHttpClientFactory? httpClients = null)
    {
        _clients = new OpenAIClientFactory(httpClients);
    }

    /// <inheritdoc />
    public string Kind => OpenAIChatClientFactory.KindName;

    /// <inheritdoc />
    public Result<IEmbeddingGenerator<string, Embedding<float>>> Create(AIProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // 没写嵌入模型：没法调用，按配置缺项返回
        if (string.IsNullOrWhiteSpace(options.EmbeddingModel))
        {
            return Error.Validation(AIErrors.RequestInvalid, AIMessages.ProviderInvalid, MessageArguments.Of(("name", options.Name), ("reason", "EmbeddingModel is required")));
        }

        return Result.Success(_clients.Create(options).GetEmbeddingClient(options.EmbeddingModel).AsIEmbeddingGenerator(options.EmbeddingDimensions));
    }
}
