// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.RegularExpressions;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 读取并校验应用清单
/// </summary>
/// <remarks>
/// 全部问题一次列出
/// </remarks>
internal static partial class AppManifestReader
{
    /// <summary>
    /// 默认文件名
    /// </summary>
    public const string DefaultFileName = "xihan.app.json";

    /// <summary>
    /// 从文件读取
    /// </summary>
    /// <remarks>
    /// 文件不存在由调用方先判断
    /// </remarks>
    /// <param name="path">清单文件路径</param>
    /// <returns>合法的清单；解析不了或校验不过时为失败，带上全部问题</returns>
    public static Result<AppManifest> Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        AppManifest? manifest;
        try
        {
            using var stream = File.OpenRead(path);
            manifest = JsonSerializer.Deserialize(stream, AppManifestJsonContext.Default.AppManifest);
        }
        catch (JsonException exception)
        {
            // 不是合法 JSON，或字段类型对不上
            return Invalid(path, exception.Message);
        }

        // 整份文件只写了 null
        if (manifest is null)
        {
            return Invalid(path, "the document is null");
        }

        // 项目与构建上下文的相对路径都以清单所在目录为起点校验
        var problems = Validate(manifest, Path.GetDirectoryName(Path.GetFullPath(path))!);
        return problems.Count == 0 ? manifest : Invalid(path, string.Join("; ", problems));
    }

    /// <summary>
    /// 校验，返回全部问题（空表示合法）
    /// </summary>
    /// <param name="manifest">已解析的清单</param>
    /// <param name="manifestDirectory">清单所在目录</param>
    /// <returns>全部问题的说明；没有问题时为空集合</returns>
    public static IReadOnlyList<string> Validate(AppManifest manifest, string manifestDirectory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(manifestDirectory);
        var problems = new List<string>();
        // 应用名会用作 k8s 资源名与标签，要符合 DNS 标签
        if (!DnsLabel().IsMatch(manifest.Name))
        {
            problems.Add($"name '{manifest.Name}' must be a DNS label (^[a-z][a-z0-9-]{{0,62}}$ not ending with '-')");
        }

        // 项目必填，且文件要存在
        if (string.IsNullOrWhiteSpace(manifest.Project))
        {
            problems.Add("project is required");
        }
        else if (!File.Exists(Path.Combine(manifestDirectory, manifest.Project)))
        {
            problems.Add($"project '{manifest.Project}' does not exist next to the manifest");
        }

        // 构建上下文不能为空白，且目录要存在
        if (string.IsNullOrWhiteSpace(manifest.Build.Context))
        {
            problems.Add("build.context must not be blank");
        }
        else if (!Directory.Exists(Path.Combine(manifestDirectory, manifest.Build.Context)))
        {
            problems.Add($"build.context '{manifest.Build.Context}' does not exist relative to the manifest");
        }

        // 档位只有这三种
        if (manifest.Profile is not ("minimal" or "standard" or "full"))
        {
            problems.Add($"profile '{manifest.Profile}' must be minimal, standard or full");
        }

        // 镜像仓库可以不写（用应用名），写了就不能是空白
        if (manifest.Image.Repository is { } repository && string.IsNullOrWhiteSpace(repository))
        {
            problems.Add("image.repository must not be blank");
        }

        // 标签有缺省值，只有显式写成空白才会走到这里
        if (string.IsNullOrWhiteSpace(manifest.Image.Tag))
        {
            problems.Add("image.tag must not be blank");
        }

        // 端口要在合法范围内，gRPC 端口还不能与 HTTP 端口相同
        if (manifest.Ports.Http is < 1 or > 65535)
        {
            problems.Add("ports.http must be between 1 and 65535");
        }

        if (manifest.Ports.Grpc is { } grpc && (grpc is < 1 or > 65535 || grpc == manifest.Ports.Http))
        {
            problems.Add("ports.grpc must be between 1 and 65535 and differ from ports.http");
        }

        // 逐个核对绑定：名字、类型与自定义的 Secret 名
        foreach (var (name, binding) in manifest.Bindings)
        {
            if (!BindingName().IsMatch(name))
            {
                problems.Add($"binding name '{name}' must match ^[a-z][a-z0-9-]*$");
            }

            // 写成了 null：反序列化不核对集合里的值，在这里报出来
            if (binding is null)
            {
                problems.Add($"binding '{name}' must not be null");
                continue;
            }

            // 类型决定部署哪种后端，不认识就没法生成
            if (BindingKind.Find(binding.Type) is null)
            {
                problems.Add($"binding '{name}' has unknown type '{binding.Type}'; expected {string.Join(", ", BindingKind.All.Select(static k => k.Type))}");
            }

            if (binding.Secret is { } secret && !DnsLabel().IsMatch(secret))
            {
                problems.Add($"binding '{name}' secret '{secret}' must be a DNS label");
            }
        }

        // 挂载路径是容器里的绝对路径
        if (!manifest.Config.MountPath.StartsWith('/'))
        {
            problems.Add("config.mountPath must be an absolute path");
        }

        foreach (var file in manifest.Config.Files)
        {
            // 配置文件只能与清单同目录，写成 ConfigMap 的键时不带目录
            if (string.IsNullOrWhiteSpace(file) || file.Contains('/', StringComparison.Ordinal) || file.Contains('\\', StringComparison.Ordinal))
            {
                problems.Add($"config.files entry '{file}' must be a file name without directories");
            }
        }

        // 启动探针的总时长至少要容得下一个周期
        if (manifest.Probes.PeriodSeconds < 1 || manifest.Probes.TimeoutSeconds < 1 || manifest.Probes.StartupSeconds < manifest.Probes.PeriodSeconds)
        {
            problems.Add("probes: periodSeconds and timeoutSeconds must be at least 1 and startupSeconds at least periodSeconds");
        }

        // 停机宽限与副本数都至少为 1
        if (manifest.Shutdown.GraceSeconds < 1)
        {
            problems.Add("shutdown.graceSeconds must be at least 1");
        }

        // 请求与限制各有 CPU、内存两项，写了才核对格式
        foreach (var (label, quantities) in new[] { ("requests", manifest.Resources?.Requests), ("limits", manifest.Resources?.Limits) })
        {
            foreach (var (field, value) in new[] { ("cpu", quantities?.Cpu), ("memory", quantities?.Memory) })
            {
                if (value is not null && !Quantity().IsMatch(value))
                {
                    problems.Add($"resources.{label}.{field} '{value}' is not a Kubernetes quantity");
                }
            }
        }

        if (manifest.Replicas < 1)
        {
            problems.Add("replicas must be at least 1");
        }

        // 伸缩范围要自洽：最少不小于 1，最多不小于最少，CPU 目标是百分比
        if (manifest.Scaling is { } scaling && (scaling.Min < 1 || scaling.Max < scaling.Min || scaling.CpuPercent is < 1 or > 100))
        {
            problems.Add("scaling: min must be at least 1, max at least min and cpuPercent between 1 and 100");
        }

        // Lease 名会用作 k8s 资源名
        if (manifest.Leader is { } leader && !DnsLabel().IsMatch(leader.Lease))
        {
            problems.Add($"leader.lease '{leader.Lease}' must be a DNS label");
        }

        foreach (var (key, value) in manifest.Environment)
        {
            // 同样可能写成了 null
            if (value is null)
            {
                problems.Add($"environment key '{key}' must not be null");
            }

            // 环境变量名要合乎 shell 的写法
            if (!EnvironmentName().IsMatch(key))
            {
                problems.Add($"environment key '{key}' must match ^[A-Za-z_][A-Za-z0-9_]*$");
            }
        }

        return problems;
    }

    /// <summary>
    /// 不合法的清单
    /// </summary>
    /// <param name="path">清单文件路径</param>
    /// <param name="reason">不合法的原因</param>
    /// <returns>清单不合法的错误</returns>
    private static Error Invalid(string path, string reason)
        => Error.Validation(CliErrors.ManifestInvalid, CliMessages.ManifestInvalid, MessageArguments.Of(("path", path), ("reason", reason)));

    /// <summary>
    /// DNS 标签
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[a-z]([a-z0-9-]{0,61}[a-z0-9])?\\z")]
    private static partial Regex DnsLabel();

    /// <summary>
    /// 绑定名
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[a-z][a-z0-9-]*\\z")]
    private static partial Regex BindingName();

    /// <summary>
    /// k8s 数量
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[0-9]+(\\.[0-9]+)?(m|k|Ki|M|Mi|G|Gi|T|Ti)?\\z")]
    private static partial Regex Quantity();

    /// <summary>
    /// 环境变量名
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*\\z")]
    private static partial Regex EnvironmentName();
}
