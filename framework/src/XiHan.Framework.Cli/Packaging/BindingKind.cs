// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 一种绑定类型在 Compose 与 Aspire 里的对应
/// </summary>
/// <param name="Type">清单里的类型</param>
/// <param name="Image">Compose 镜像</param>
/// <param name="Port">服务端口</param>
internal sealed record BindingKind(string Type, string Image, int Port)
{
    /// <summary>
    /// 全部已知类型
    /// </summary>
    /// <remarks>
    /// 与框架 Provider 清单声明的绑定类型一一对应（<c>spec/packaging/app-manifest.md</c>）：持久化 <c>connection:relational</c>、<c>Caching.Redis</c> <c>cache:distributed</c>、<c>Messaging.RabbitMQ</c> <c>queue</c>、<c>ObjectStorage.S3</c> <c>blob</c>、<c>Messaging.Kafka</c> <c>stream</c>、<c>Configuration.Nacos</c> <c>configuration:remote</c>
    /// </remarks>
    public static IReadOnlyList<BindingKind> All { get; } =
    [
        new("connection:relational", "postgres:19-alpine", 5432),
        new("cache:distributed", "redis:8-alpine", 6379),
        new("queue", "rabbitmq:4-alpine", 5672),
        new("blob", "rustfs/rustfs:1.0.7", 9000),
        new("stream", "apache/kafka:4.4.0", 9092),
        new("configuration:remote", "nacos/nacos-server:v3.3.1", 8848),
    ];

    /// <summary>
    /// 按类型找
    /// </summary>
    /// <param name="type">绑定类型</param>
    /// <returns>对应的绑定种类；没有该类型时为 <see langword="null"/></returns>
    public static BindingKind? Find(string type) => All.FirstOrDefault(k => string.Equals(k.Type, type, StringComparison.Ordinal));

    /// <summary>
    /// Compose 里注入给应用的主值（服务名即主机名）
    /// </summary>
    /// <remarks>
    /// 形式与各 Provider 读取绑定主值的方式一致：Kafka 是引导地址 <c>host:port</c>，Nacos 是服务地址 URL（路径缺省为上下文路径 <c>/nacos</c>）
    /// </remarks>
    /// <param name="binding">绑定名，也是 Compose 里的服务名</param>
    /// <param name="app">应用名，用作数据库名</param>
    /// <returns>主值文本</returns>
    public string ComposeValue(string binding, string app) => Type switch
    {
        // 关系型数据库是连接串，口令是本地试跑用的固定值
        "connection:relational" => $"Host={binding};Port={Port};Database={app};Username=xihan;Password=xihan",
        "cache:distributed" or "stream" => $"{binding}:{Port}",
        "queue" => $"amqp://guest:guest@{binding}:{Port}",
        // 其余类型都是 HTTP 服务
        _ => $"http://{binding}:{Port}",
    };

    /// <summary>
    /// 镜像名（不含标签）
    /// </summary>
    /// <remarks>
    /// Aspire 的容器资源把镜像名与标签分开传
    /// </remarks>
    public string ImageName => Image[..Image.LastIndexOf(':')];

    /// <summary>
    /// 镜像标签
    /// </summary>
    public string ImageTag => Image[(Image.LastIndexOf(':') + 1)..];

    /// <summary>
    /// 本地联调的 S3 访问密钥 ID
    /// </summary>
    /// <remarks>
    /// Compose 与 Aspire 以它启动 RustFS（<c>RUSTFS_ACCESS_KEY</c>），并作为 <c>blob</c> 绑定的属性 <c>accessKey</c> 注入应用（RFC-0016「资源绑定与配置节」）。只用于本地联调
    /// </remarks>
    public const string BlobAccessKey = "xihan";

    /// <summary>
    /// 本地联调的 S3 访问密钥
    /// </summary>
    /// <remarks>
    /// RustFS 以它启动（<c>RUSTFS_SECRET_KEY</c>），并作为 <c>blob</c> 绑定的属性 <c>secretKey</c> 注入应用；取至少 8 个字符，兼容服务多有此下限。只用于本地联调
    /// </remarks>
    public const string BlobSecretKey = "xihanxihan";

    /// <summary>
    /// 本地联调的 Nacos 容器的环境变量
    /// </summary>
    /// <remarks>
    /// standalone，三处鉴权（客户端、管理、控制台）都关：与 Redis、Kafka 一样不开认证，应用不必注入凭据。3.x 的启动脚本不论开关都要求签名令牌（Base64）与集群内身份的键值，取固定值；鉴权关掉后令牌不签发也不校验，只用于本地联调（ADR-0374）
    /// </remarks>
    public static IReadOnlyList<KeyValuePair<string, string>> NacosEnvironment { get; } =
    [
        new("MODE", "standalone"),
        new("NACOS_AUTH_ENABLE", "false"),
        new("NACOS_AUTH_ADMIN_ENABLE", "false"),
        new("NACOS_AUTH_CONSOLE_ENABLE", "false"),
        new("NACOS_AUTH_TOKEN", "eGloYW4tbG9jYWwtbmFjb3MtYXV0aC10b2tlbi0wMTIzNDU2Nzg5"),
        new("NACOS_AUTH_IDENTITY_KEY", "xihan"),
        new("NACOS_AUTH_IDENTITY_VALUE", "xihan"),
    ];
}
