// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Globalization;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 生成 Kustomize 清单
/// </summary>
/// <remarks>
/// Deployment、Service、ConfigMap、HPA、PDB、Lease 的 RBAC、Secret 示例与 kustomization
/// </remarks>
internal static partial class KustomizeGenerator
{
    /// <summary>
    /// 产物目录
    /// </summary>
    private const string Directory = "kustomize/";

    /// <summary>
    /// Service Binding 挂载根
    /// </summary>
    private const string BindingRoot = "/bindings";

    /// <summary>
    /// 卷名最多多少个字符
    /// </summary>
    /// <remarks>
    /// Kubernetes 按 DNS 标签核对
    /// </remarks>
    private const int MaxVolumeNameLength = 63;

    /// <summary>
    /// Secret 名最多多少个字符
    /// </summary>
    /// <remarks>
    /// Kubernetes 按 DNS 子域名核对，比卷名宽
    /// </remarks>
    private const int MaxSecretNameLength = 253;

    /// <summary>
    /// ConfigMap 的键最多多少个字符
    /// </summary>
    private const int MaxConfigKeyLength = 253;

    /// <summary>
    /// 标签值最多多少个字符
    /// </summary>
    private const int MaxLabelValueLength = 63;

    /// <summary>
    /// 生成全部文件
    /// </summary>
    /// <remarks>
    /// <paramref name="manifestDirectory"/> 用来读取配置文件内容
    /// </remarks>
    /// <param name="manifest">已校验的应用清单</param>
    /// <param name="manifestDirectory">清单所在目录</param>
    /// <returns>全部 Kustomize 文件</returns>
    public static IEnumerable<PackOutput> Generate(AppManifest manifest, string manifestDirectory)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(manifestDirectory);
        // Deployment 与 Service 一定有，其余按清单启用；生成一份就登记进 kustomization 的资源列表
        var resources = new List<string> { "deployment.yaml", "service.yaml" };
        yield return new PackOutput(Directory + "deployment.yaml", Deployment(manifest));
        yield return new PackOutput(Directory + "service.yaml", Service(manifest));
        // 列了配置文件才需要 ConfigMap
        if (manifest.Config.Files.Count > 0)
        {
            resources.Add("configmap.yaml");
            yield return new PackOutput(Directory + "configmap.yaml", ConfigMap(manifest, manifestDirectory));
        }

        // 设置了伸缩才有 HPA
        if (manifest.Scaling is not null)
        {
            resources.Add("hpa.yaml");
            yield return new PackOutput(Directory + "hpa.yaml", HorizontalPodAutoscaler(manifest));
        }

        // 多副本才有 PDB：只有一个副本时要求至少一个可用，会挡住节点排空
        if (ReplicaCount(manifest) > 1)
        {
            resources.Add("pdb.yaml");
            yield return new PackOutput(Directory + "pdb.yaml", PodDisruptionBudget(manifest));
        }

        // 要选主才需要读写 Lease 的权限
        if (manifest.Leader is not null)
        {
            resources.Add("rbac.yaml");
            yield return new PackOutput(Directory + "rbac.yaml", Rbac(manifest));
        }

        // 绑定的 Secret 只给示例，不登记进资源列表，不会被一起部署
        if (manifest.Bindings.Count > 0)
        {
            yield return new PackOutput(Directory + "bindings.example.yaml", BindingSecrets(manifest));
        }

        yield return new PackOutput(Directory + "kustomization.yaml", Kustomization(manifest, resources));
    }

    /// <summary>
    /// 副本数：有伸缩时取最少副本
    /// </summary>
    /// <param name="manifest">应用清单</param>
    /// <returns>副本数</returns>
    private static int ReplicaCount(AppManifest manifest) => manifest.Scaling?.Min ?? manifest.Replicas;

    /// <summary>
    /// 各绑定的 Secret 名
    /// </summary>
    /// <remarks>
    /// Deployment 与 Secret 示例各取一次，同一份清单每次得到的相同
    /// </remarks>
    /// <param name="manifest">应用清单</param>
    /// <returns>绑定名到 Secret 名的映射：清单指定的原样用，没有指定的是「应用名-绑定名」，Kubernetes 不接受时改写</returns>
    private static Dictionary<string, string> SecretNames(AppManifest manifest)
    {
        // 清单指定的名字先占住：改写出来的名字不能指到别的绑定的 Secret 上
        var specified = manifest.Bindings.Where(static b => b.Value.Secret is not null).ToDictionary(static b => b.Key, static b => b.Value.Secret!, StringComparer.Ordinal);
        var names = BindingNames(manifest.Bindings.Keys.Where(binding => !specified.ContainsKey(binding)), manifest.Name + "-", MaxSecretNameLength, specified.Values);
        foreach (var (binding, secret) in specified)
        {
            names.Add(binding, secret);
        }

        return names;
    }

    /// <summary>
    /// 由绑定名得到一组 Kubernetes 接受、改写后互不重复的名字
    /// </summary>
    /// <remarks>
    /// 清单已校验过绑定名以小写字母开头、只有小写字母、数字与连字符；Kubernetes 另外不许以连字符结尾，并限制长度
    /// </remarks>
    /// <param name="bindings">绑定名</param>
    /// <param name="prefix">加在绑定名前面的前缀</param>
    /// <param name="maxLength">连同前缀最多多少个字符</param>
    /// <param name="reserved">改写时要避开的名字</param>
    /// <returns>绑定名到名字的映射；接受的就是前缀加绑定名，其余去掉结尾的连字符并截短，重名时加数字</returns>
    private static Dictionary<string, string> BindingNames(IEnumerable<string> bindings, string prefix, int maxLength, IEnumerable<string> reserved)
    {
        var names = bindings.ToDictionary(static binding => binding, binding => prefix + binding, StringComparer.Ordinal);
        var rejected = names.Where(name => name.Value.Length > maxLength || name.Value.EndsWith('-')).OrderBy(static name => name.Key, StringComparer.Ordinal).ToList();
        // 能原样用的先占住，由改写的让开；要改写的原名留在里面也无妨，改写结果不会与它们相同
        var taken = new HashSet<string>(names.Values.Concat(reserved), StringComparer.Ordinal);
        foreach (var (binding, name) in rejected)
        {
            names[binding] = UniqueName.Take(taken, name.TrimEnd('-'), "-", maxLength);
        }

        return names;
    }

    /// <summary>
    /// 各配置文件在 ConfigMap 里的键
    /// </summary>
    /// <remarks>
    /// 键只许字母、数字与 <c>-</c> <c>_</c> <c>.</c>，文件名还可以有空格、中文等。ConfigMap 与 Deployment 各取一次，同一份清单每次得到的相同
    /// </remarks>
    /// <param name="manifest">应用清单</param>
    /// <returns>文件名与键，按清单里的次序，同一个文件只算一次；能当键的就是文件名，其余把不许的字符换成 <c>-</c> 并截短，重名时加数字</returns>
    private static List<(string File, string Key)> ConfigKeys(AppManifest manifest)
    {
        var files = manifest.Config.Files.Distinct(StringComparer.Ordinal).ToList();
        var keys = files.ToDictionary(static file => file, StringComparer.Ordinal);
        // 能原样当键的先占住，由改写的让开；要改写的原名留在里面也无妨，改写结果不会与它们相同
        var taken = new HashSet<string>(files, StringComparer.Ordinal);
        foreach (var file in files.Where(static file => file.Length > MaxConfigKeyLength || NotInConfigKey().IsMatch(file)).Order(StringComparer.Ordinal))
        {
            keys[file] = UniqueName.Take(taken, NotInConfigKey().Replace(file, "-"), "-", MaxConfigKeyLength);
        }

        return [.. files.Select(file => (file, keys[file]))];
    }

    /// <summary>
    /// ConfigMap 的键里不许有的一段字符
    /// </summary>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("[^-._a-zA-Z0-9]+")]
    private static partial Regex NotInConfigKey();

    /// <summary>
    /// 公共标签
    /// </summary>
    /// <param name="yaml">要写入的文本</param>
    /// <param name="indent">缩进的空格数</param>
    /// <param name="manifest">应用清单</param>
    /// <returns>传入的 <paramref name="yaml"/>，供继续拼接</returns>
    private static YamlText Labels(YamlText yaml, int indent, AppManifest manifest)
        => yaml.Pair(indent, "app.kubernetes.io/name", manifest.Name)
            .Pair(indent, "app.kubernetes.io/version", LabelValue(manifest.Image.Tag))
            .Pair(indent, "xihan.profile", manifest.Profile);

    /// <summary>
    /// 把镜像标签变成 Kubernetes 接受的标签值
    /// </summary>
    /// <remarks>
    /// 标签值只许字母、数字与 <c>-</c> <c>_</c> <c>.</c>，首尾要是字母或数字，也可以为空；镜像标签比它宽，最长 128 个字符，后面还可以带 <c>@sha256:</c> 摘要。
    /// 这个标签只给人看，选择器不用它，改写不影响流量与滚动更新
    /// </remarks>
    /// <param name="tag">清单里的镜像标签</param>
    /// <returns>合法的原样返回；其余把不许的字符换成 <c>-</c>、超长的从末尾截短，再去掉首尾的符号，全是符号时为空字符串</returns>
    private static string LabelValue(string tag)
    {
        char[] symbols = ['-', '_', '.'];
        var value = string.Concat(tag.Select(c => char.IsAsciiLetterOrDigit(c) || symbols.Contains(c) ? c : '-')).TrimStart(symbols);
        // 先截短再去掉结尾的符号：截口可能正好落在符号上
        return (value.Length > MaxLabelValueLength ? value[..MaxLabelValueLength] : value).TrimEnd(symbols);
    }

    /// <summary>
    /// Deployment
    /// </summary>
    /// <param name="manifest">应用清单</param>
    /// <returns>文件全文</returns>
    private static string Deployment(AppManifest manifest)
    {
        var yaml = new YamlText()
            .Line(0, "apiVersion: apps/v1")
            .Line(0, "kind: Deployment")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name)
            .Line(2, "labels:");
        Labels(yaml, 4, manifest)
            .Line(0, "spec:")
            .Pair(2, "replicas", ReplicaCount(manifest))
            .Line(2, "selector:")
            .Line(4, "matchLabels:")
            .Pair(6, "app.kubernetes.io/name", manifest.Name)
            .Line(2, "template:")
            .Line(4, "metadata:")
            .Line(6, "labels:");
        Labels(yaml, 8, manifest)
            .Line(4, "spec:");
        // 要选主：以有 Lease 权限的 ServiceAccount 运行
        if (manifest.Leader is not null)
        {
            yaml.Pair(6, "serviceAccountName", manifest.Name);
        }

        // Pod 的终止宽限比内核的停止宽限长，内核来得及自己收尾
        yaml.Pair(6, "terminationGracePeriodSeconds", manifest.Shutdown.TerminationGracePeriodSeconds)
            .Line(6, "securityContext:")
            .Pair(8, "runAsNonRoot", true)
            .Line(8, "seccompProfile:")
            .Pair(10, "type", "RuntimeDefault")
            .Line(6, "containers:")
            .Line(8, "- name: app")
            .Pair(10, "image", manifest.ImageReference)
            .Line(10, "ports:")
            .Line(12, "- name: http")
            .Pair(14, "containerPort", manifest.Ports.Http);
        // 有独立的 gRPC 端口才多开一个
        if (manifest.Ports.Grpc is { } grpc)
        {
            yaml.Line(12, "- name: grpc").Pair(14, "containerPort", grpc);
        }

        yaml.Line(10, "env:");
        Env(yaml, "XiHan__Kernel__StopTimeoutSeconds", manifest.Shutdown.GraceSeconds.ToString(CultureInfo.InvariantCulture));
        // 告诉内核从哪个目录读挂载进来的绑定
        if (manifest.Bindings.Count > 0)
        {
            Env(yaml, "SERVICE_BINDING_ROOT", BindingRoot);
        }

        // 配置文件挂成目录，宿主把目录里的 JSON 加为配置源
        if (manifest.Config.Files.Count > 0)
        {
            Env(yaml, "XIHAN_CONFIG_PATH", manifest.Config.MountPath);
            // ConfigMap 更新以符号链接切换，inotify 监视看不到；轮询监视才能触发重载
            Env(yaml, "DOTNET_USE_POLLING_FILE_WATCHER", "1");
        }

        // 选主用的 Lease 名，以及标识本节点的 Pod 名与命名空间
        if (manifest.Leader is { } leader)
        {
            Env(yaml, "XiHan__Scheduling__Kubernetes__Lease", leader.Lease);
            FieldEnv(yaml, "XIHAN_POD_NAME", "metadata.name");
            FieldEnv(yaml, "POD_NAMESPACE", "metadata.namespace");
        }

        foreach (var (key, value) in manifest.Environment.OrderBy(static e => e.Key, StringComparer.Ordinal))
        {
            Env(yaml, key, value);
        }

        // 三个探针；启动探针的失败次数由允许的启动总时长换算
        Probe(yaml, "startupProbe", "/health/startup", manifest.Probes, manifest.Probes.StartupFailureThreshold);
        Probe(yaml, "readinessProbe", "/health/ready", manifest.Probes, 3);
        Probe(yaml, "livenessProbe", "/health/live", manifest.Probes, 3);
        // 没写资源数量时不限制
        if (manifest.Resources is { } resources)
        {
            yaml.Line(10, "resources:");
            Quantities(yaml, "requests", resources.Requests);
            Quantities(yaml, "limits", resources.Limits);
        }

        // 容器的安全设置：不许提权、根文件系统只读、去掉全部能力；/tmp 另挂可写的临时卷
        yaml.Line(10, "securityContext:")
            .Pair(12, "allowPrivilegeEscalation", false)
            .Pair(12, "readOnlyRootFilesystem", true)
            .Line(12, "capabilities:")
            .Line(14, "drop:")
            .Line(16, "- ALL")
            .Line(10, "volumeMounts:")
            .Line(12, "- name: tmp")
            .Pair(14, "mountPath", "/tmp");
        // 每个绑定的 Secret 挂成一个以绑定名命名的只读目录；卷名可能改写过，目录名不变，内核按它认绑定
        var volumes = BindingNames(manifest.Bindings.Keys, "binding-", MaxVolumeNameLength, []);
        foreach (var binding in manifest.Bindings.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            yaml.Line(12, "- name: " + volumes[binding])
                .Pair(14, "mountPath", BindingRoot + "/" + binding)
                .Pair(14, "readOnly", true);
        }

        // 配置目录的挂载点
        if (manifest.Config.Files.Count > 0)
        {
            yaml.Line(12, "- name: config")
                .Pair(14, "mountPath", manifest.Config.MountPath)
                .Pair(14, "readOnly", true);
        }

        // 卷的声明与上面的挂载点一一对应
        yaml.Line(6, "volumes:")
            .Line(8, "- name: tmp")
            .Line(10, "emptyDir: {}");
        var secrets = SecretNames(manifest);
        foreach (var binding in manifest.Bindings.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            yaml.Line(8, "- name: " + volumes[binding])
                .Line(10, "secret:")
                .Pair(12, "secretName", secrets[binding]);
        }

        // 配置目录的内容来自 ConfigMap
        if (manifest.Config.Files.Count > 0)
        {
            yaml.Line(8, "- name: config")
                .Line(10, "configMap:")
                .Pair(12, "name", manifest.Name + "-config");
            var keys = ConfigKeys(manifest);
            // 有键名改写过：逐个映射回原来的文件名，宿主按文件名排先后；写了 items 就只挂列出的，所以要列全
            if (keys.Any(static entry => entry.File != entry.Key))
            {
                yaml.Line(12, "items:");
                foreach (var (file, key) in keys)
                {
                    yaml.Line(14, "- key: " + YamlText.Scalar(key)).Pair(16, "path", file);
                }
            }
        }

        return yaml.ToString();
    }

    /// <summary>
    /// 一个环境变量
    /// </summary>
    /// <param name="yaml">要写入的文本</param>
    /// <param name="name">变量名</param>
    /// <param name="value">变量值</param>
    private static void Env(YamlText yaml, string name, string value) => yaml.Line(12, "- name: " + name).Pair(14, "value", value);

    /// <summary>
    /// 一个取自 Pod 字段的环境变量
    /// </summary>
    /// <param name="yaml">要写入的文本</param>
    /// <param name="name">变量名</param>
    /// <param name="fieldPath">Pod 字段的路径</param>
    private static void FieldEnv(YamlText yaml, string name, string fieldPath)
        => yaml.Line(12, "- name: " + name)
            .Line(14, "valueFrom:")
            .Line(16, "fieldRef:")
            .Pair(18, "fieldPath", fieldPath);

    /// <summary>
    /// 一个 HTTP 探针
    /// </summary>
    /// <param name="yaml">要写入的文本</param>
    /// <param name="kind">探针种类，也是写出的键</param>
    /// <param name="path">探测的 HTTP 路径</param>
    /// <param name="probes">探测周期与超时</param>
    /// <param name="failureThreshold">连续失败多少次算不通过</param>
    private static void Probe(YamlText yaml, string kind, string path, ProbeSettings probes, int failureThreshold)
        => yaml.Line(10, kind + ":")
            .Line(12, "httpGet:")
            .Pair(14, "path", path)
            .Pair(14, "port", "http")
            .Pair(12, "periodSeconds", probes.PeriodSeconds)
            .Pair(12, "timeoutSeconds", probes.TimeoutSeconds)
            .Pair(12, "failureThreshold", failureThreshold);

    /// <summary>
    /// 一组资源数量
    /// </summary>
    /// <param name="yaml">要写入的文本</param>
    /// <param name="key"><c>requests</c> 或 <c>limits</c></param>
    /// <param name="quantities">CPU 与内存数量；为 <see langword="null"/> 时不写这一组</param>
    private static void Quantities(YamlText yaml, string key, ResourceQuantities? quantities)
    {
        // 两项都没写时整组省略，不留下空的键
        if (quantities is null || (quantities.Cpu is null && quantities.Memory is null))
        {
            return;
        }

        yaml.Line(12, key + ":");
        // 只写给出的那一项
        if (quantities.Cpu is { } cpu)
        {
            yaml.Pair(14, "cpu", cpu);
        }

        if (quantities.Memory is { } memory)
        {
            yaml.Pair(14, "memory", memory);
        }
    }

    /// <summary>
    /// Service
    /// </summary>
    /// <param name="manifest">应用清单</param>
    /// <returns>文件全文</returns>
    private static string Service(AppManifest manifest)
    {
        var yaml = new YamlText()
            .Line(0, "apiVersion: v1")
            .Line(0, "kind: Service")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name)
            .Line(2, "labels:");
        Labels(yaml, 4, manifest)
            .Line(0, "spec:")
            .Pair(2, "type", "ClusterIP")
            .Line(2, "selector:")
            .Pair(4, "app.kubernetes.io/name", manifest.Name)
            .Line(2, "ports:")
            .Line(4, "- name: http")
            .Pair(6, "port", manifest.Ports.Http)
            .Pair(6, "targetPort", "http");
        // 有独立的 gRPC 端口才多暴露一个
        if (manifest.Ports.Grpc is { } grpc)
        {
            yaml.Line(4, "- name: grpc").Pair(6, "port", grpc).Pair(6, "targetPort", "grpc");
        }

        return yaml.ToString();
    }

    /// <summary>
    /// ConfigMap：列出的文件存在时嵌入内容，否则为空对象
    /// </summary>
    /// <param name="manifest">应用清单</param>
    /// <param name="manifestDirectory">清单所在目录，配置文件相对它</param>
    /// <returns>文件全文</returns>
    private static string ConfigMap(AppManifest manifest, string manifestDirectory)
    {
        var yaml = new YamlText()
            .Line(0, "apiVersion: v1")
            .Line(0, "kind: ConfigMap")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name + "-config")
            .Line(0, "data:");
        // 每个配置文件成为一个键；文件还不存在时写一个空对象占位
        foreach (var (file, key) in ConfigKeys(manifest))
        {
            var path = Path.Combine(manifestDirectory, file);
            yaml.Block(2, YamlText.Scalar(key), File.Exists(path) ? File.ReadAllText(path) : "{}\n");
        }

        return yaml.ToString();
    }

    /// <summary>
    /// HPA
    /// </summary>
    /// <param name="manifest">设置了伸缩的应用清单</param>
    /// <returns>文件全文</returns>
    private static string HorizontalPodAutoscaler(AppManifest manifest)
        => new YamlText()
            .Line(0, "apiVersion: autoscaling/v2")
            .Line(0, "kind: HorizontalPodAutoscaler")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name)
            .Line(0, "spec:")
            .Line(2, "scaleTargetRef:")
            .Pair(4, "apiVersion", "apps/v1")
            .Pair(4, "kind", "Deployment")
            .Pair(4, "name", manifest.Name)
            .Pair(2, "minReplicas", manifest.Scaling!.Min)
            .Pair(2, "maxReplicas", manifest.Scaling.Max)
            .Line(2, "metrics:")
            .Line(4, "- type: Resource")
            .Line(6, "resource:")
            .Pair(8, "name", "cpu")
            .Line(8, "target:")
            .Pair(10, "type", "Utilization")
            .Pair(10, "averageUtilization", manifest.Scaling.CpuPercent)
            .ToString();

    /// <summary>
    /// PDB：至少一个可用
    /// </summary>
    /// <param name="manifest">应用清单</param>
    /// <returns>文件全文</returns>
    private static string PodDisruptionBudget(AppManifest manifest)
        => new YamlText()
            .Line(0, "apiVersion: policy/v1")
            .Line(0, "kind: PodDisruptionBudget")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name)
            .Line(0, "spec:")
            .Pair(2, "minAvailable", 1)
            .Line(2, "selector:")
            .Line(4, "matchLabels:")
            .Pair(6, "app.kubernetes.io/name", manifest.Name)
            .ToString();

    /// <summary>
    /// Lease 的 ServiceAccount、Role 与 RoleBinding
    /// </summary>
    /// <remarks>
    /// 只授予领导选举用到的动作：读取、整体替换与创建；<c>create</c> 不能按资源名限定，单独一条
    /// </remarks>
    /// <param name="manifest">设置了选主的应用清单</param>
    /// <returns>文件全文</returns>
    private static string Rbac(AppManifest manifest)
        => new YamlText()
            .Line(0, "apiVersion: v1")
            .Line(0, "kind: ServiceAccount")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name)
            .Line(0, "---")
            .Line(0, "apiVersion: rbac.authorization.k8s.io/v1")
            .Line(0, "kind: Role")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name + "-leader")
            .Line(0, "rules:")
            .Line(2, "- apiGroups: [\"coordination.k8s.io\"]")
            .Line(4, "resources: [\"leases\"]")
            .Line(4, "resourceNames: [" + YamlText.Scalar(manifest.Leader!.Lease) + "]")
            .Line(4, "verbs: [\"get\", \"update\"]")
            .Line(2, "- apiGroups: [\"coordination.k8s.io\"]")
            .Line(4, "resources: [\"leases\"]")
            .Line(4, "verbs: [\"create\"]")
            .Line(0, "---")
            .Line(0, "apiVersion: rbac.authorization.k8s.io/v1")
            .Line(0, "kind: RoleBinding")
            .Line(0, "metadata:")
            .Pair(2, "name", manifest.Name + "-leader")
            .Line(0, "subjects:")
            .Line(2, "- kind: ServiceAccount")
            .Pair(4, "name", manifest.Name)
            .Line(0, "roleRef:")
            .Pair(2, "apiGroup", "rbac.authorization.k8s.io")
            .Pair(2, "kind", "Role")
            .Pair(2, "name", manifest.Name + "-leader")
            .ToString();

    /// <summary>
    /// 绑定 Secret 的示例，不进 kustomization
    /// </summary>
    /// <remarks>
    /// 按 Service Binding 规范写 <c>type</c> 与 <c>uri</c>，另以注释列出该类型可单独给出的凭据键
    /// </remarks>
    /// <param name="manifest">应用清单</param>
    /// <returns>文件全文</returns>
    private static string BindingSecrets(AppManifest manifest)
    {
        var yaml = new YamlText().Line(0, "# 示例：按 Service Binding 规范为每个绑定创建 Secret，再挂到 " + BindingRoot + "/<绑定名>；真实值不要提交到仓库。");
        var secrets = SecretNames(manifest);
        var first = true;
        foreach (var (binding, settings) in manifest.Bindings.OrderBy(static b => b.Key, StringComparer.Ordinal))
        {
            // 第二个起先写文档分隔符，多份 Secret 放在同一个文件里
            if (!first)
            {
                yaml.Line(0, "---");
            }

            first = false;
            yaml.Line(0, "apiVersion: v1")
                .Line(0, "kind: Secret")
                .Line(0, "metadata:")
                .Pair(2, "name", secrets[binding])
                .Line(0, "stringData:")
                .Pair(2, "type", settings.Type)
                .Pair(2, "uri", "<" + binding + " connection string>");
            // 凭据也可以单独成键：Provider 以绑定的这些属性覆盖配置节里的同类键（RFC-0016「资源绑定与配置节」），按需取消注释
            foreach (var key in CredentialKeys(settings.Type))
            {
                yaml.Line(2, "# " + key + ": <" + binding + " " + key + ">");
            }
        }

        return yaml.ToString();
    }

    /// <summary>
    /// 绑定类型可单独给出的凭据属性
    /// </summary>
    /// <remarks>
    /// 与各 Provider 读取的绑定属性一致；关系型数据库的凭据在连接串里，没有单独的键。<c>blob</c> 的会话令牌随临时凭据一起下发（ADR-0281、ADR-0294）
    /// </remarks>
    /// <param name="type">绑定类型</param>
    /// <returns>可单独成键的凭据属性名；没有时为空数组</returns>
    private static string[] CredentialKeys(string type) => type switch
    {
        "cache:distributed" or "queue" or "configuration:remote" => ["username", "password"],
        "blob" => ["accessKey", "secretKey", "sessionToken"],
        "stream" => ["security.protocol", "sasl.mechanism", "sasl.username", "sasl.password"],
        _ => [],
    };

    /// <summary>
    /// kustomization
    /// </summary>
    /// <param name="manifest">应用清单</param>
    /// <param name="resources">已生成的资源文件名</param>
    /// <returns>文件全文</returns>
    private static string Kustomization(AppManifest manifest, IReadOnlyList<string> resources)
    {
        var yaml = new YamlText()
            .Line(0, "apiVersion: kustomize.config.k8s.io/v1beta1")
            .Line(0, "kind: Kustomization")
            .Line(0, "resources:");
        foreach (var resource in resources)
        {
            yaml.Line(2, "- " + resource);
        }

        // 镜像名取最后一个冒号之前的部分，仓库地址里的端口不受影响；标签单独写，升级时只改这里
        yaml.Line(0, "images:")
            .Line(2, "- name: " + YamlText.Scalar(manifest.ImageReference.Contains(':', StringComparison.Ordinal) ? manifest.ImageReference[..manifest.ImageReference.LastIndexOf(':')] : manifest.ImageReference))
            .Pair(4, "newTag", manifest.Image.Tag);
        return yaml.ToString();
    }
}
