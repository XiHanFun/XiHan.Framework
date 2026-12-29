// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.AI.Abstractions.Providers;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.AI.OpenAI;

/// <summary>
/// <c>Kind = openai</c> 的聊天客户端工厂
/// </summary>
/// <remarks>
/// <c>OpenAIClient.GetChatClient(ChatModel).AsIChatClient()</c> 外包一层函数调用循环，工具调用自动执行
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class OpenAIChatClientFactory : IChatClientFactory
{
    /// <summary>
    /// 种类
    /// </summary>
    public const string KindName = "openai";

    /// <summary>
    /// 客户端工厂
    /// </summary>
    private readonly OpenAIClientFactory _clients;

    /// <summary>
    /// 日志工厂（可无）
    /// </summary>
    private readonly ILoggerFactory? _loggers;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="httpClients">HttpClient 工厂；为 <see langword="null"/> 时走 SDK 自己的传输</param>
    /// <param name="loggers">日志工厂</param>
    public OpenAIChatClientFactory(IHttpClientFactory? httpClients = null, ILoggerFactory? loggers = null)
    {
        _clients = new OpenAIClientFactory(httpClients);
        _loggers = loggers;
    }

    /// <inheritdoc />
    public string Kind => KindName;

    /// <inheritdoc />
    public Result<IChatClient> Create(AIProviderOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // 没写聊天模型：没法调用，按配置缺项返回
        if (string.IsNullOrWhiteSpace(options.ChatModel))
        {
            return Error.Validation(AIErrors.RequestInvalid, AIMessages.ProviderInvalid, MessageArguments.Of(("name", options.Name), ("reason", "ChatModel is required")));
        }

        // 外面包一层函数调用：模型要求调用工具时自动执行并把结果送回模型
        var client = _clients.Create(options).GetChatClient(options.ChatModel).AsIChatClient();
        return Result.Success(client.AsBuilder().UseFunctionInvocation(_loggers).Build());
    }
}
