// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Jobs;

namespace XiHan.Framework.Scheduling.Kubernetes;

/// <summary>
/// Kubernetes 领导选举选项
/// </summary>
/// <remarks>
/// 从配置节 <c>XiHan:Scheduling:Kubernetes</c> 显式读取：<c>Lease</c>、<c>Namespace</c>、<c>Holder</c>、<c>ApiServer</c>、<c>TokenPath</c>、<c>CertificateAuthorityPath</c>。没给的值按 Pod 内的约定解析：命名空间读 ServiceAccount 挂载或 <c>POD_NAMESPACE</c>，持有者读 <c>XIHAN_POD_NAME</c> / <c>HOSTNAME</c>，API Server 读 <c>KUBERNETES_SERVICE_HOST</c> / <c>PORT</c>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public sealed partial record KubernetesSchedulingOptions
{
    /// <summary>
    /// 配置节
    /// </summary>
    public const string ConfigurationSection = "XiHan:Scheduling:Kubernetes";

    /// <summary>
    /// 调度器默认竞争的资源名
    /// </summary>
    /// <remarks>
    /// 它映射到 <see cref="Lease"/>，其他资源映射到 <c>&lt;Lease&gt;-&lt;资源&gt;</c>
    /// </remarks>
    public const string DefaultResource = "scheduling.jobs";

    /// <summary>
    /// ServiceAccount 挂载目录
    /// </summary>
    private const string ServiceAccountDirectory = "/var/run/secrets/kubernetes.io/serviceaccount";

    /// <summary>
    /// 调度器租约的 Lease 名（DNS 标签）
    /// </summary>
    /// <remarks>
    /// 默认 <c>xihan-scheduler</c>
    /// </remarks>
    public string Lease
    {
        get => field;
        init => field = DnsLabel().IsMatch(value ?? string.Empty) ? value! : throw new ArgumentException($"Lease name '{value}' must be a DNS label.", nameof(value));
    } = "xihan-scheduler";

    /// <summary>
    /// 命名空间
    /// </summary>
    /// <remarks>
    /// 为 <see langword="null"/> 时解析 ServiceAccount 挂载的 namespace 文件、环境变量 <c>POD_NAMESPACE</c>，最后 <c>default</c>。给出时必须是 RFC 1123 标签（小写字母、数字与连字符，首尾是字母或数字，至多 63 个字符），否则抛出 <see cref="ArgumentException"/>（ADR-0358）：它写进 Lease 的请求路径，不合文法的值到请求时才失败。按 Pod 约定解析出的值不核对
    /// </remarks>
    public string? Namespace
    {
        get => field;
        init => field = value is null || NamespaceLabel().IsMatch(value) ? value : throw new ArgumentException($"The namespace '{value}' must be an RFC 1123 DNS label.", nameof(value));
    }

    /// <summary>
    /// 持有者标识
    /// </summary>
    /// <remarks>
    /// 为空时解析环境变量 <c>XIHAN_POD_NAME</c>、<c>HOSTNAME</c>，最后机器名。不能有孤立的代理项（ADR-0348）：它写进 Lease 的 <c>holderIdentity</c>，JSON 写出器把孤立的代理项换成 U+FFFD，Lease 上看到的就不是配置的持有者
    /// </remarks>
    public string? Holder
    {
        get => field;
        init => field = value is null || !UnicodeText.HasLoneSurrogate(value) ? value : throw new ArgumentException("The holder identity must not contain lone surrogates.", nameof(value));
    }

    /// <summary>
    /// API Server 地址
    /// </summary>
    /// <remarks>
    /// 为空时由 <c>KUBERNETES_SERVICE_HOST</c> / <c>KUBERNETES_SERVICE_PORT</c> 拼出，没有时 <c>https://kubernetes.default.svc</c>
    /// </remarks>
    public Uri? ApiServer { get; init; }

    /// <summary>
    /// 直接给定的 Bearer 令牌（测试用）
    /// </summary>
    /// <remarks>
    /// 为空时每次请求从 <see cref="TokenPath"/> 读取，以跟上投射令牌的轮换
    /// </remarks>
    public string? Token { get; init; }

    /// <summary>
    /// ServiceAccount 令牌文件
    /// </summary>
    public string TokenPath { get; init; } = ServiceAccountDirectory + "/token";

    /// <summary>
    /// API Server 的 CA 证书文件
    /// </summary>
    /// <remarks>
    /// 不存在时用系统信任
    /// </remarks>
    public string CertificateAuthorityPath { get; init; } = ServiceAccountDirectory + "/ca.crt";

    /// <summary>
    /// 从配置读取
    /// </summary>
    /// <param name="configuration">应用配置</param>
    /// <returns>选项；没有配置的键保留默认值</returns>
    public static KubernetesSchedulingOptions FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(ConfigurationSection);
        var options = new KubernetesSchedulingOptions();
        // 以下各项配置了才覆盖默认值，空白视为没有配置
        if (section["Lease"] is { } lease && !string.IsNullOrWhiteSpace(lease))
        {
            options = options with { Lease = lease };
        }

        // 命名空间：没配置时按 Pod 约定解析
        if (section["Namespace"] is { } ns && !string.IsNullOrWhiteSpace(ns))
        {
            options = options with { Namespace = ns };
        }

        // 持有者标识：没配置时取环境变量里的 Pod 名或主机名
        if (section["Holder"] is { } holder && !string.IsNullOrWhiteSpace(holder))
        {
            options = options with { Holder = holder };
        }

        // API Server 地址：必须是绝对 URI，否则启动时就报错
        if (section["ApiServer"] is { } server && !string.IsNullOrWhiteSpace(server))
        {
            options = Uri.TryCreate(server, UriKind.Absolute, out var uri)
                ? options with { ApiServer = uri }
                : throw new ArgumentException($"{ConfigurationSection}:ApiServer must be an absolute URI, but was '{server}'.");
        }

        // 令牌文件：默认是 ServiceAccount 挂载的令牌
        if (section["TokenPath"] is { } tokenPath && !string.IsNullOrWhiteSpace(tokenPath))
        {
            options = options with { TokenPath = tokenPath };
        }

        // CA 证书文件：默认是 ServiceAccount 挂载的 CA
        if (section["CertificateAuthorityPath"] is { } caPath && !string.IsNullOrWhiteSpace(caPath))
        {
            options = options with { CertificateAuthorityPath = caPath };
        }

        return options;
    }

    /// <summary>
    /// 解析命名空间
    /// </summary>
    /// <returns>命名空间</returns>
    internal string ResolveNamespace()
    {
        // 给出的值在 init 时已按 RFC 1123 标签核对过，不会是空白
        if (Namespace is not null)
        {
            return Namespace;
        }

        var file = ServiceAccountDirectory + "/namespace";
        // 没有给出：读 ServiceAccount 挂载的命名空间文件
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } mounted)
        {
            return mounted;
        }

        // 也没有挂载：看环境变量，再没有就用 default
        return Environment.GetEnvironmentVariable("POD_NAMESPACE") is { Length: > 0 } env ? env : "default";
    }

    /// <summary>
    /// 解析持有者标识
    /// </summary>
    /// <returns>持有者标识</returns>
    internal string ResolveHolder()
        => !string.IsNullOrWhiteSpace(Holder) ? Holder
            : Environment.GetEnvironmentVariable("XIHAN_POD_NAME") is { Length: > 0 } pod ? pod
            : Environment.GetEnvironmentVariable("HOSTNAME") is { Length: > 0 } host ? host
            : Environment.MachineName;

    /// <summary>
    /// 解析 API Server 地址
    /// </summary>
    /// <returns>API Server 的地址</returns>
    internal Uri ResolveApiServer()
    {
        // 给出了地址：直接用
        if (ApiServer is not null)
        {
            return ApiServer;
        }

        var host = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST");
        // 不在 Pod 里（没有注入环境变量）：用集群内的默认域名
        if (string.IsNullOrWhiteSpace(host))
        {
            return new Uri("https://kubernetes.default.svc");
        }

        var port = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_PORT");
        // IPv6 地址要加方括号
        var authority = host.Contains(':', StringComparison.Ordinal) ? "[" + host + "]" : host;
        return new Uri($"https://{authority}:{(string.IsNullOrWhiteSpace(port) ? "443" : port)}");
    }

    /// <summary>
    /// 资源对应的 Lease 名
    /// </summary>
    /// <remarks>
    /// 默认资源用 <see cref="Lease"/>，其他资源追加成 <c>&lt;Lease&gt;-&lt;资源&gt;</c>（点与下划线换成连字符，截到 63 字符）
    /// </remarks>
    /// <param name="resource">资源名</param>
    /// <returns>Lease 名</returns>
    internal string LeaseNameFor(JobName resource)
    {
        // 默认资源就用配置的 Lease 名，不加后缀
        if (string.Equals(resource.Value, DefaultResource, StringComparison.Ordinal))
        {
            return Lease;
        }

        var name = Lease + "-" + resource.Value.Replace('.', '-').Replace('_', '-');
        // 截断可能让末尾落在连字符上：去掉它，保持是合法的名字
        return name.Length <= 63 ? name : name[..63].TrimEnd('-');
    }

    /// <summary>
    /// DNS 标签
    /// </summary>
    /// <returns>匹配 Lease 名的正则</returns>
    [GeneratedRegex("^[a-z]([a-z0-9-]{0,61}[a-z0-9])?\\z")]
    private static partial Regex DnsLabel();

    /// <summary>
    /// 命名空间的 RFC 1123 标签
    /// </summary>
    /// <remarks>
    /// 与 <see cref="DnsLabel"/> 只差在可以以数字开头：Kubernetes 的命名空间按 RFC 1123 标签核对
    /// </remarks>
    /// <returns>匹配命名空间的正则</returns>
    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\z")]
    private static partial Regex NamespaceLabel();

    /// <summary>
    /// 打印成员，凭据以 <see cref="Redaction.Mask"/> 代替
    /// </summary>
    /// <remarks>
    /// 记录的 <c>ToString()</c> 经它输出：对象可能整个进日志与异常消息，服务账号令牌（令牌文件路径照常打印）不能明文出现（RFC-0014「选项里的凭据」）。其余成员同编译器生成的写法；新加属性时在这里一并补上，架构测试 <c>CredentialRedactionTests</c> 会核对
    /// </remarks>
    /// <param name="builder">输出</param>
    /// <returns>恒为真：总有成员要打印</returns>
    private bool PrintMembers(StringBuilder builder)
    {
        // 凭据只打印遮蔽文本，null 仍打印为空：看得出有没有配置，看不到值
        builder.Append("Lease = ").Append(Lease)
            .Append(", Namespace = ").Append(Namespace)
            .Append(", Holder = ").Append(Holder)
            .Append(", ApiServer = ").Append(ApiServer)
            .Append(", Token = ").Append(Redaction.Redact(Token))
            .Append(", TokenPath = ").Append(TokenPath)
            .Append(", CertificateAuthorityPath = ").Append(CertificateAuthorityPath);
        return true;
    }
}
