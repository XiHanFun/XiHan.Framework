// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;
using XiHan.Framework.AI.Abstractions;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.AI.Mcp;

/// <summary>
/// 外部 MCP 工具的能力包入口
/// </summary>
/// <remarks>
/// 提供 <c>ai.mcp@1</c>：登记 <see cref="McpConnector"/> 与命名客户端 <see cref="HttpClientName"/>；没有配置节，装配与启动不触网。连哪些服务、放行哪些工具、谁能用由应用决定
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class McpClientFeature : IFeature
{
    /// <summary>
    /// 发请求用的命名 HttpClient
    /// </summary>
    /// <remarks>
    /// 缺省过出站地址策略、不跟随重定向、不收 Cookie、不写追踪上下文头。应用可以给这个名字再挂处理器（如出站日志），它们看不到密钥
    /// </remarks>
    public const string HttpClientName = "xihan.ai.mcp";

    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.ai.mcp",
        Package = "XiHan.Framework.AI.Mcp",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Provider,
        Provides = [new CapabilityDeclaration(AICapabilities.Mcp, AICapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(McpClientFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 交给模型的失败文案在 AI 的消息目录里；只装本特性时没有别人登记它
        context.Services.AddMessageCatalog(AIMessages.Catalog);
        context.Services.AddHttpClient(HttpClientName).UseSocketsHttpHandler(static (handler, services) =>
        {
            // 地址来自应用的数据，对方是第三方：连接时检查落到哪个地址
            services.GetRequiredService<OutboundAddressPolicy>().Apply(handler);
            // 密钥跟着每个请求重新写入，跟随重定向会把它带到别的地方去
            handler.AllowAutoRedirect = false;
            // 处理器是各条连接共用的，收了 Cookie 就会串到别人的会话里
            handler.UseCookies = false;
            // 不把内部的追踪 ID 与 Baggage 发给第三方；正文里的由 McpEndpointHandler 去掉
            handler.ActivityHeadersPropagator = null;
        });
        // 写密钥的处理器放到最里层：等应用挂的处理器都登记完再加，不管它们写在本特性之前还是之后，都看不到密钥
        context.Services.PostConfigure<HttpClientFactoryOptions>(HttpClientName, static options => options.HttpMessageHandlerBuilderActions.Add(static builder => builder.AdditionalHandlers.Add(new McpSecretHandler())));
        context.Services.AddSingleton(static services => new McpConnector(
            services.GetRequiredService<IHttpMessageHandlerFactory>(),
            services.GetRequiredService<TimeProvider>(),
            services.GetRequiredService<ILoggerFactory>(),
            services.GetService<IHostEnvironment>()));
    }
}
