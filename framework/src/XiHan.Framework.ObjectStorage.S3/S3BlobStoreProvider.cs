// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Amazon.S3;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.ObjectStorage.Abstractions.Blobs;
using XiHan.Framework.ObjectStorage.Abstractions.Stores;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.ObjectStorage.S3;

/// <summary>
/// 命名存储实例的 S3 Provider（名 <c>s3</c>）
/// </summary>
/// <remarks>
/// 设置的键同 <see cref="S3ObjectStorageOptions"/>（不含探测间隔），每个实例按自己的端点、区域与密钥建客户端。实例必须给出 <c>AccessKey</c> 与 <c>SecretKey</c>：设置可以由租户填写（ADR-0117），没给密钥就用宿主的 AWS 凭据链，等于把宿主的身份借给了填设置的人；只给一项总是拒绝，两项都不给只在运营方打开 <see cref="AmbientCredentialsKey"/> 时允许（ADR-0178）。实例被替换、移除或注册表停止时停止重试并释放客户端。定义可能来自应用的库（RFC-0012），客户端过出站地址策略，自建存储的地址要放行（ADR-0117）。设置里配代理只在运营方打开 <see cref="AllowProxyKey"/> 时允许（ADR-0294）：过策略的是代理的地址，端点由代理去连（ADR-0281），策略放行了一个内网代理时，填设置的人就能经它到达策略本来拒绝的地址；没打开时配了代理是定义不合法，原因不带代理的取值。会话令牌、请求超时与尝试次数同样在设置里，成组的设置只给一部分是定义不合法。<c>ConditionalWrites</c> 开启（缺省）时建实例时在实例的 <c>HealthBucket</c> 里探一次服务是否认条件写入（含分片上传的条件完成，ADR-0089）：探明不认、被拒绝或探测桶不存在都不建，<c>CreateAsync</c> 返回 <c>OBJECTSTORAGE_UNAVAILABLE_003</c>、<c>OBJECTSTORAGE_DENIED_002</c> 或 <c>OBJECTSTORAGE_NOTFOUND_001</c> 的失败结果，注册表照这个结果不登记实例（ADR-0093）；只有连不上照常建出实例，在后台按退避重试，探明之前不覆盖写入返回 <c>OBJECTSTORAGE_UNAVAILABLE_004</c>（ADR-0090）；关闭时建实例不发请求。健康探测按实例的 <c>HealthBucket</c> HEAD 桶（没配时列桶），连通之后再看条件写入是否已确认。实例同时是 <c>IBlobMultipartStore</c> 与 <c>IBlobUrlSigner</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed class S3BlobStoreProvider : IBlobStoreProvider
{
    /// <summary>
    /// Provider 名
    /// </summary>
    public const string ProviderName = "s3";

    /// <summary>
    /// 允许命名实例不给密钥、使用宿主 AWS 凭据链的配置键
    /// </summary>
    /// <remarks>
    /// 运营方的开关，缺省 <see langword="false"/>；实例自己的设置里不能打开它（ADR-0178）
    /// </remarks>
    public const string AmbientCredentialsKey = S3ObjectStorageOptions.ConfigurationSection + ":NamedInstancesUseAmbientCredentials";

    /// <summary>
    /// 允许命名实例在设置里配 HTTP 代理的配置键
    /// </summary>
    /// <remarks>
    /// 运营方的开关，缺省 <see langword="false"/>；与 <see cref="AmbientCredentialsKey"/> 一样不在实例设置的键里，实例自己打不开它。缺省实例的代理不受它约束（ADR-0294）
    /// </remarks>
    public const string AllowProxyKey = S3ObjectStorageOptions.ConfigurationSection + ":NamedInstancesAllowProxy";

    /// <summary>
    /// 命名实例不给密钥时是否用宿主的 AWS 凭据链
    /// </summary>
    private readonly bool _ambientCredentials;

    /// <summary>
    /// 命名实例能否在设置里配代理
    /// </summary>
    private readonly bool _allowProxy;

    /// <summary>
    /// 时钟
    /// </summary>
    private readonly TimeProvider _clock;

    /// <summary>
    /// 条件写入状态的日志
    /// </summary>
    private readonly ILogger _logger;

    /// <summary>
    /// 按选项建客户端
    /// </summary>
    /// <remarks>
    /// 缺省建出过出站地址策略的客户端；测试换成替身
    /// </remarks>
    private readonly Func<S3ObjectStorageOptions, IAmazonS3> _clients;

    /// <summary>
    /// 日志工厂
    /// </summary>
    private readonly ILoggerFactory _loggerFactory;

    /// <summary>
    /// 创建
    /// </summary>
    /// <param name="clock">时钟（单次探测的超时、后台重试的退避都按它计时）</param>
    /// <param name="loggerFactory">日志工厂（条件写入的状态变化记日志）</param>
    /// <param name="addresses">出站地址策略：实例的端点可能来自应用的库，建出的客户端都过它（ADR-0117）</param>
    /// <remarks>
    /// 命名实例必须自带密钥、不能配代理（两个运营方开关都按关闭）
    /// </remarks>
    public S3BlobStoreProvider(TimeProvider clock, ILoggerFactory loggerFactory, OutboundAddressPolicy addresses)
        : this(clock, loggerFactory, GuardedClients(addresses), ambientCredentials: false, allowProxy: false)
    {
    }

    /// <summary>
    /// 创建，按配置决定命名实例能否不给密钥、能否配代理
    /// </summary>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="addresses">出站地址策略</param>
    /// <param name="configuration">读 <see cref="AmbientCredentialsKey"/> 与 <see cref="AllowProxyKey"/>；容器按这个构造建 Provider</param>
    /// <exception cref="ArgumentException"><see cref="AmbientCredentialsKey"/> 或 <see cref="AllowProxyKey"/> 不是布尔值</exception>
    public S3BlobStoreProvider(TimeProvider clock, ILoggerFactory loggerFactory, OutboundAddressPolicy addresses, IConfiguration configuration)
        : this(clock, loggerFactory, GuardedClients(addresses), SwitchFrom(configuration, AmbientCredentialsKey), SwitchFrom(configuration, AllowProxyKey))
    {
    }

    /// <summary>
    /// 创建，客户端由 <paramref name="clients"/> 按选项建出
    /// </summary>
    /// <remarks>
    /// 两个运营方开关都按关闭
    /// </remarks>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="clients">按存储选项建出 S3 客户端的方法</param>
    internal S3BlobStoreProvider(TimeProvider clock, ILoggerFactory loggerFactory, Func<S3ObjectStorageOptions, IAmazonS3> clients)
        : this(clock, loggerFactory, clients, ambientCredentials: false, allowProxy: false)
    {
    }

    /// <summary>
    /// 创建，客户端由 <paramref name="clients"/> 按选项建出，并指定命名实例能否不给密钥、能否配代理
    /// </summary>
    /// <param name="clock">时钟</param>
    /// <param name="loggerFactory">日志工厂</param>
    /// <param name="clients">按存储选项建出 S3 客户端的方法</param>
    /// <param name="ambientCredentials">为真时命名实例可以不给密钥，改用宿主的 AWS 凭据链</param>
    /// <param name="allowProxy">为真时命名实例可以在设置里配代理</param>
    internal S3BlobStoreProvider(TimeProvider clock, ILoggerFactory loggerFactory, Func<S3ObjectStorageOptions, IAmazonS3> clients, bool ambientCredentials, bool allowProxy)
    {
        _ambientCredentials = ambientCredentials;
        _allowProxy = allowProxy;
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _loggerFactory = loggerFactory ?? throw new ArgumentNullException(nameof(loggerFactory));
        _logger = loggerFactory.CreateLogger<S3ConditionalWriteGate>();
        _clients = clients ?? throw new ArgumentNullException(nameof(clients));
    }

    /// <inheritdoc />
    public string Name => ProviderName;

    /// <inheritdoc />
    public async ValueTask<Result<IBlobStore>> CreateAsync(BlobStoreDefinition definition, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(definition);
        S3ObjectStorageOptions options;
        try
        {
            // 先核对定义本身，不发请求：设置能解析、有探测用的桶、给了密钥、没有越权配代理
            options = S3ObjectStorageOptions.FromSettings(definition.Settings);
            S3ConditionalWriteProbe.RequireBucket(options, string.Empty);
            RequireCredentials(options, _ambientCredentials);
            RequireProxyAllowed(options, _allowProxy);
        }
        catch (ArgumentException exception)
        {
            // 设置不合法：是定义的问题，把报错作为原因交给调用方
            return BlobStoreFailures.DefinitionInvalid(definition, exception.Message);
        }

        // 每个实例有自己的客户端与条件写入状态，都归这个实例所有
        var client = _clients(options);
        var conditionalWrites = S3ConditionalWriteGate.Create(client, options, multipart: true, _clock, _logger, definition.Name);
        try
        {
            // 每个实例各探一次：命名实例可能指向不同的服务。探明不认、被拒绝或缺桶都不建——不覆盖写入不会落到不认条件写入的服务上，
            // 配置错误在登记实例时就报给调用方；只有暂时连不上照常建出，后台重试，探明之前不覆盖写入由状态拒绝
            var started = await conditionalWrites.StartAsync(cancellationToken).ConfigureAwait(false);
            // 探明不能用：先停掉探测、释放客户端，再把探测的错误交给调用方
            if (started.IsFailure)
            {
                await conditionalWrites.DisposeAsync().ConfigureAwait(false);
                client.Dispose();
                return started.Error!;
            }

            return new S3BlobStore(client, options, _clock, _loggerFactory, conditionalWrites, owned: true);
        }
        catch
        {
            // 取消或实现缺陷：照常传播，先释放已建的客户端
            await conditionalWrites.DisposeAsync().ConfigureAwait(false);
            client.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask<Result> ProbeAsync(IBlobStore store, CancellationToken cancellationToken)
        => (store as S3BlobStore ?? throw new ArgumentException("The store was not created by the S3 provider.", nameof(store))).ProbeAsync(cancellationToken);

    /// <summary>
    /// 核对命名实例的密钥
    /// </summary>
    /// <remarks>
    /// 设置可以由租户填写：没给密钥时 SDK 走默认凭据链（环境变量、配置文件、实例角色），等于以宿主的身份访问任何它能访问的桶（ADR-0178）。只给一项在读取设置时已经拒绝（两项密钥成对，ADR-0294）
    /// </remarks>
    /// <param name="options">从设置解析出的选项</param>
    /// <param name="ambientCredentials">运营方是否允许命名实例用宿主的 AWS 凭据链</param>
    /// <exception cref="ArgumentException">两项密钥都没给而运营方没有打开环境凭据</exception>
    private static void RequireCredentials(S3ObjectStorageOptions options, bool ambientCredentials)
    {
        if (options.AccessKey is null && !ambientCredentials)
        {
            throw new ArgumentException($"Named S3 instances must set 'AccessKey' and 'SecretKey'. Using the host's ambient AWS credentials for named instances requires the operator to set '{AmbientCredentialsKey}' to true.");
        }
    }

    /// <summary>
    /// 核对命名实例的代理
    /// </summary>
    /// <remarks>
    /// 过出站地址策略的是代理的地址、目标归代理管：策略放行了一个内网正向代理时，填设置的人就能经它到达策略本来拒绝的地址，所以由运营方决定（ADR-0294）。读取设置时已核对成组，有主机就是配了代理；消息只写键名，不带代理的任何取值
    /// </remarks>
    /// <param name="options">从设置解析出的选项</param>
    /// <param name="allowProxy">运营方是否允许命名实例配代理</param>
    /// <exception cref="ArgumentException">配了代理而运营方没有打开 <see cref="AllowProxyKey"/></exception>
    private static void RequireProxyAllowed(S3ObjectStorageOptions options, bool allowProxy)
    {
        if (options.ProxyHost is not null && !allowProxy)
        {
            throw new ArgumentException($"Named S3 instances must not set 'ProxyHost', 'ProxyPort', 'ProxyUserName' or 'ProxyPassword'. Letting named instances use a proxy requires the operator to set '{AllowProxyKey}' to true.");
        }
    }

    /// <summary>
    /// 读一个运营方开关
    /// </summary>
    /// <remarks>
    /// 没配为 <see langword="false"/>；不是布尔值时抛出（<see cref="ConfigurationValues.ReadBoolean"/>）
    /// </remarks>
    /// <param name="configuration">宿主配置</param>
    /// <param name="key">开关的配置键</param>
    /// <returns>开关打开为真；没有配置时为假</returns>
    private static bool SwitchFrom(IConfiguration configuration, string key)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return ConfigurationValues.ReadBoolean(configuration, key) ?? false;
    }

    /// <summary>
    /// 按选项建出过出站地址策略的客户端
    /// </summary>
    /// <param name="addresses">出站地址策略，拦下不允许访问的地址</param>
    /// <returns>按存储选项建出 S3 客户端的方法</returns>
    private static Func<S3ObjectStorageOptions, IAmazonS3> GuardedClients(OutboundAddressPolicy addresses)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        return options => S3ObjectStorageFeature.CreateClient(options, new S3OutboundHttpClientFactory(addresses));
    }
}
