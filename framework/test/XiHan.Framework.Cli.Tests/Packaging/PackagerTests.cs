// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.RegularExpressions;
using XiHan.Framework.Cli.Packaging;

namespace XiHan.Framework.Cli.Tests.Packaging;

/// <summary>
/// 各生成器：Dockerfile、Kustomize、Compose 与 Aspire 的关键内容与条件产物
/// </summary>
public sealed partial class PackagerTests
{
    /// <summary>
    /// 从夹具读清单并生成全部产物
    /// </summary>
    private static (AppManifest Manifest, Dictionary<string, string> Files) Generate(ManifestFixture fixture, PackKinds kinds = PackKinds.All)
    {
        var manifest = AppManifestReader.Read(fixture.ManifestPath).ValueOrThrow();
        var outputs = Packager.Generate(manifest, fixture.Directory, fixture.OutputDirectory, kinds);
        return (manifest, outputs.ToDictionary(static o => o.Path, static o => o.Content, StringComparer.Ordinal));
    }

    [Fact]
    public void Dockerfile_IsMultiStageChiseledAndNonRoot()
    {
        using var fixture = new ManifestFixture();
        var (_, files) = Generate(fixture, PackKinds.Dockerfile);
        var dockerfile = files["Dockerfile"];

        Assert.Contains("FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build", dockerfile, StringComparison.Ordinal);
        Assert.Contains("RUN dotnet publish \"Orders.csproj\" --configuration Release --arch $TARGETARCH --output /app/publish --self-contained false", dockerfile, StringComparison.Ordinal);
        Assert.Contains("FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS runtime", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ENV Kestrel__Endpoints__Http__Url=http://0.0.0.0:8080", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ENV Kestrel__Endpoints__Grpc__Url=http://0.0.0.0:8081 Kestrel__Endpoints__Grpc__Protocols=Http2", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ENV XiHan__Kernel__StopTimeoutSeconds=20", dockerfile, StringComparison.Ordinal);
        Assert.Contains("EXPOSE 8080 8081", dockerfile, StringComparison.Ordinal);
        Assert.Contains("USER $APP_UID", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ENTRYPOINT [\"dotnet\", \"Orders.dll\"]", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("clang", dockerfile, StringComparison.Ordinal);
        Assert.Contains("**/bin/", files["Dockerfile.dockerignore"], StringComparison.Ordinal);

        // 就绪探针：构建阶段从内联源码编译（框架依赖），整个发布目录复制进运行镜像
        Assert.Contains("COPY <<\"EOF\" /xihan/healthprobe-src/XiHanHealthProbe.csproj\n", dockerfile, StringComparison.Ordinal);
        Assert.Contains("COPY <<\"EOF\" /xihan/healthprobe-src/Program.cs\n", dockerfile, StringComparison.Ordinal);
        Assert.Contains("RUN dotnet publish /xihan/healthprobe-src/XiHanHealthProbe.csproj --configuration Release --output /xihan/healthprobe-src/publish\n", dockerfile, StringComparison.Ordinal);
        Assert.Contains("COPY --from=build /xihan/healthprobe-src/publish /xihan/healthprobe\n", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("<PublishAot>", dockerfile, StringComparison.Ordinal);
        Assert.True(dockerfile.IndexOf("XiHanHealthProbe.csproj --configuration", StringComparison.Ordinal) < dockerfile.IndexOf("COPY . .", StringComparison.Ordinal), "the probe is built before the application sources so its layers stay cached");
    }

    [Fact]
    public void Dockerfile_WithBuildContext_PublishesTheProjectRelativeToTheContext()
    {
        using var fixture = new ManifestFixture("""{ "name": "simple", "project": "Orders.csproj", "build": { "context": ".." } }""");
        var (_, files) = Generate(fixture, PackKinds.Dockerfile | PackKinds.Compose);
        var folder = Path.GetFileName(fixture.Directory);

        Assert.Contains($"RUN dotnet publish \"{folder}/Orders.csproj\"", files["Dockerfile"], StringComparison.Ordinal);
        Assert.Contains($"context: ../..\n      dockerfile: {folder}/deploy/Dockerfile\n", files["compose.yaml"], StringComparison.Ordinal);
    }

    [Fact]
    public void Dockerfile_Aot_UsesRuntimeDepsAndNativeEntryPoint()
    {
        using var fixture = new ManifestFixture("""{ "name": "simple", "project": "Orders.csproj", "image": { "aot": true } }""");
        var (_, files) = Generate(fixture, PackKinds.Dockerfile);
        var dockerfile = files["Dockerfile"];

        Assert.Contains("apt-get install -y --no-install-recommends clang zlib1g-dev", dockerfile, StringComparison.Ordinal);
        Assert.Contains("--self-contained true -p:PublishAot=true", dockerfile, StringComparison.Ordinal);
        Assert.Contains("FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled AS runtime", dockerfile, StringComparison.Ordinal);
        Assert.Contains("ENTRYPOINT [\"./Orders\"]", dockerfile, StringComparison.Ordinal);
        Assert.Contains("EXPOSE 8080\n", dockerfile, StringComparison.Ordinal);
        Assert.DoesNotContain("Grpc", dockerfile, StringComparison.Ordinal);

        // runtime-deps 里没有 dotnet：就绪探针也以 Native AOT 发布（项目里声明 PublishAot），只复制原生可执行文件
        Assert.Contains("    <PublishAot>true</PublishAot>\n  </PropertyGroup>", dockerfile, StringComparison.Ordinal);
        Assert.Contains("RUN dotnet publish /xihan/healthprobe-src/XiHanHealthProbe.csproj --configuration Release --arch $TARGETARCH --output /xihan/healthprobe-src/publish\n", dockerfile, StringComparison.Ordinal);
        Assert.Contains("COPY --from=build /xihan/healthprobe-src/publish/XiHanHealthProbe /xihan/healthprobe/XiHanHealthProbe\n", dockerfile, StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_HealthCheck_ProbesTheReadyEndpointWithTheBundledProbe()
    {
        using var fixture = new ManifestFixture();
        var compose = Generate(fixture, PackKinds.Compose).Files["compose.yaml"];

        Assert.Contains("    healthcheck:\n      test: [\"CMD\", \"dotnet\", \"/xihan/healthprobe/XiHanHealthProbe.dll\", \"8080\", \"/health/ready\"]\n      interval: 10s\n      timeout: 3s\n      start_period: 45s\n", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("--version", compose, StringComparison.Ordinal);

        // AOT：运行镜像里没有 dotnet，直接执行原生探针
        using var aot = new ManifestFixture("""{ "name": "simple", "project": "Orders.csproj", "ports": { "http": 9000 }, "image": { "aot": true } }""");
        var aotCompose = Generate(aot, PackKinds.Compose).Files["compose.yaml"];
        Assert.Contains("test: [\"CMD\", \"/xihan/healthprobe/XiHanHealthProbe\", \"9000\", \"/health/ready\"]\n      interval: 10s\n      timeout: 2s\n      start_period: 60s\n", aotCompose, StringComparison.Ordinal);
        Assert.DoesNotContain("\"dotnet\"", aotCompose, StringComparison.Ordinal);
    }

    [Fact]
    public void Kustomize_MapsProbesShutdownBindingsConfigScalingAndLeader()
    {
        using var fixture = new ManifestFixture();
        var (_, files) = Generate(fixture, PackKinds.Kustomize);

        Assert.Equal(["kustomize/bindings.example.yaml", "kustomize/configmap.yaml", "kustomize/deployment.yaml", "kustomize/hpa.yaml", "kustomize/kustomization.yaml", "kustomize/pdb.yaml", "kustomize/rbac.yaml", "kustomize/service.yaml"], files.Keys.Order(StringComparer.Ordinal));
        var deployment = files["kustomize/deployment.yaml"];
        Assert.Contains("replicas: 2\n", deployment, StringComparison.Ordinal);
        Assert.Contains("serviceAccountName: orders\n", deployment, StringComparison.Ordinal);
        Assert.Contains("terminationGracePeriodSeconds: 25\n", deployment, StringComparison.Ordinal);
        Assert.Contains("image: ghcr.io/acme/orders:1.2.0\n", deployment, StringComparison.Ordinal);
        Assert.Contains("- name: XiHan__Kernel__StopTimeoutSeconds\n              value: \"20\"", deployment, StringComparison.Ordinal);
        Assert.Contains("- name: SERVICE_BINDING_ROOT\n              value: /bindings", deployment, StringComparison.Ordinal);
        Assert.Contains("- name: XIHAN_CONFIG_PATH\n              value: /etc/xihan", deployment, StringComparison.Ordinal);
        Assert.Contains("- name: XiHan__Scheduling__Kubernetes__Lease\n              value: orders-scheduler", deployment, StringComparison.Ordinal);
        Assert.Contains("fieldPath: metadata.name", deployment, StringComparison.Ordinal);
        Assert.Contains("- name: POD_NAMESPACE\n              valueFrom:\n                fieldRef:\n                  fieldPath: metadata.namespace", deployment, StringComparison.Ordinal);
        Assert.Contains("- name: DOTNET_USE_POLLING_FILE_WATCHER\n              value: \"1\"", deployment, StringComparison.Ordinal);
        Assert.Contains("- name: ASPNETCORE_ENVIRONMENT\n              value: Production", deployment, StringComparison.Ordinal);
        // 启动探针阈值 = ⌈45 / 10⌉ = 5
        Assert.Contains("startupProbe:\n            httpGet:\n              path: /health/startup\n              port: http\n            periodSeconds: 10\n            timeoutSeconds: 3\n            failureThreshold: 5", deployment, StringComparison.Ordinal);
        Assert.Contains("path: /health/ready", deployment, StringComparison.Ordinal);
        Assert.Contains("path: /health/live", deployment, StringComparison.Ordinal);
        Assert.Contains("requests:\n              cpu: 250m\n              memory: 256Mi", deployment, StringComparison.Ordinal);
        Assert.Contains("limits:\n              cpu: \"1\"\n              memory: 512Mi", deployment, StringComparison.Ordinal);
        Assert.Contains("readOnlyRootFilesystem: true", deployment, StringComparison.Ordinal);
        Assert.Contains("mountPath: /bindings/db\n              readOnly: true", deployment, StringComparison.Ordinal);
        Assert.Contains("secretName: orders-db", deployment, StringComparison.Ordinal);
        Assert.Contains("secretName: orders-cache", deployment, StringComparison.Ordinal);
        Assert.Contains("name: orders-config", deployment, StringComparison.Ordinal);

        Assert.Contains("- name: grpc\n      port: 8081\n      targetPort: grpc", files["kustomize/service.yaml"], StringComparison.Ordinal);
        var configMap = files["kustomize/configmap.yaml"];
        Assert.Contains("appsettings.Production.json: |\n    {\n      \"Logging\"", configMap, StringComparison.Ordinal);
        Assert.Contains("missing.json: |\n    {}", configMap, StringComparison.Ordinal);
        Assert.Contains("minReplicas: 2\n  maxReplicas: 6", files["kustomize/hpa.yaml"], StringComparison.Ordinal);
        Assert.Contains("averageUtilization: 60", files["kustomize/hpa.yaml"], StringComparison.Ordinal);
        Assert.Contains("minAvailable: 1", files["kustomize/pdb.yaml"], StringComparison.Ordinal);
        // 只授予选举真正用到的动作：读（GET）、整体替换（PUT）与创建（POST），多一个都不给
        Assert.Contains("resourceNames: [orders-scheduler]\n    verbs: [\"get\", \"update\"]\n", files["kustomize/rbac.yaml"], StringComparison.Ordinal);
        Assert.Contains("resources: [\"leases\"]\n    verbs: [\"create\"]\n", files["kustomize/rbac.yaml"], StringComparison.Ordinal);
        Assert.Contains("kind: RoleBinding", files["kustomize/rbac.yaml"], StringComparison.Ordinal);
        Assert.Contains("type: connection:relational", files["kustomize/bindings.example.yaml"], StringComparison.Ordinal);
        // 凭据属性以注释列出，与 Provider 读取的绑定属性一致；关系型数据库的凭据在连接串里，没有单独的键
        var secrets = files["kustomize/bindings.example.yaml"];
        Assert.Contains("uri: \"<cache connection string>\"\n  # username: <cache username>\n  # password: <cache password>\n", secrets, StringComparison.Ordinal);
        Assert.Contains("uri: \"<queue connection string>\"\n  # username: <queue username>\n  # password: <queue password>\n", secrets, StringComparison.Ordinal);
        Assert.Contains("uri: \"<blob connection string>\"\n  # accessKey: <blob accessKey>\n  # secretKey: <blob secretKey>\n  # sessionToken: <blob sessionToken>\n", secrets, StringComparison.Ordinal);
        Assert.DoesNotContain("<db username>", secrets, StringComparison.Ordinal);
        var kustomization = files["kustomize/kustomization.yaml"];
        Assert.Contains("resources:\n  - deployment.yaml\n  - service.yaml\n  - configmap.yaml\n  - hpa.yaml\n  - pdb.yaml\n  - rbac.yaml\n", kustomization, StringComparison.Ordinal);
        Assert.DoesNotContain("bindings.example.yaml", kustomization, StringComparison.Ordinal);
        Assert.Contains("- name: ghcr.io/acme/orders\n    newTag: \"1.2.0\"", kustomization, StringComparison.Ordinal);
    }

    [Fact]
    public void Kustomize_MinimalManifest_SkipsOptionalResources()
    {
        using var fixture = new ManifestFixture("""{ "name": "simple", "project": "Orders.csproj" }""");
        var (_, files) = Generate(fixture, PackKinds.Kustomize);

        Assert.Equal(["kustomize/deployment.yaml", "kustomize/kustomization.yaml", "kustomize/service.yaml"], files.Keys.Order(StringComparer.Ordinal));
        var deployment = files["kustomize/deployment.yaml"];
        Assert.Contains("replicas: 1\n", deployment, StringComparison.Ordinal);
        Assert.Contains("terminationGracePeriodSeconds: 35\n", deployment, StringComparison.Ordinal);
        Assert.DoesNotContain("SERVICE_BINDING_ROOT", deployment, StringComparison.Ordinal);
        Assert.DoesNotContain("serviceAccountName", deployment, StringComparison.Ordinal);
        Assert.DoesNotContain("resources:", deployment, StringComparison.Ordinal);
        Assert.Contains("failureThreshold: 6", deployment, StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_AddsOneServicePerBinding_WithBindingEnvironment()
    {
        using var fixture = new ManifestFixture();
        var (_, files) = Generate(fixture, PackKinds.Compose);
        var compose = files["compose.yaml"];

        Assert.Contains("name: orders\n", compose, StringComparison.Ordinal);
        Assert.Contains("context: ..\n      dockerfile: deploy/Dockerfile\n", compose, StringComparison.Ordinal);
        Assert.Contains("- \"8080:8080\"\n      - \"8081:8081\"", compose, StringComparison.Ordinal);
        Assert.Contains("stop_grace_period: 20s", compose, StringComparison.Ordinal);
        Assert.Contains("XiHan__Bindings__db__type: connection:relational\n      XiHan__Bindings__db__value: \"Host=db;Port=5432;Database=orders;Username=xihan;Password=xihan\"", compose, StringComparison.Ordinal);
        Assert.Contains("XiHan__Bindings__cache__value: cache:6379", compose, StringComparison.Ordinal);
        Assert.Contains("XiHan__Bindings__queue__value: amqp://guest:guest@queue:5672", compose, StringComparison.Ordinal);
        Assert.Contains("XiHan__Bindings__blob__value: http://blob:9000\n      XiHan__Bindings__blob__accessKey: xihan\n      XiHan__Bindings__blob__secretKey: xihanxihan\n", compose, StringComparison.Ordinal);
        Assert.Contains("  blob:\n    image: rustfs/rustfs:1.0.7\n    environment:\n      RUSTFS_ACCESS_KEY: xihan\n      RUSTFS_SECRET_KEY: xihanxihan\n    healthcheck:\n      test: [\"CMD\", \"curl\", \"-fs\", \"http://localhost:9000/health\"]\n      interval: 5s\n    volumes:\n      - blob-data:/data\n", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("minio", compose, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("XiHan__Bindings__queue__password", compose, StringComparison.Ordinal);
        Assert.Contains("depends_on:\n      blob:\n        condition: service_healthy", compose, StringComparison.Ordinal);
        Assert.Contains("  db:\n    image: postgres:19-alpine", compose, StringComparison.Ordinal);
        Assert.Contains("      interval: 5s\n    volumes:\n      - db-data:/var/lib/postgresql\n", compose, StringComparison.Ordinal);
        Assert.Contains("  cache:\n    image: redis:8-alpine", compose, StringComparison.Ordinal);
        Assert.Contains("  queue:\n    image: rabbitmq:4-alpine", compose, StringComparison.Ordinal);
        Assert.Contains("volumes:\n  blob-data: {}\n  db-data: {}", compose, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("db-", "cache", "binding-db", "orders-db", "binding-cache", "orders-cache")]
    [InlineData("db-", "db", "binding-db-2", "orders-db-2", "binding-db", "orders-db")]
    [InlineData("db--", "db-", "binding-db-2", "orders-db-2", "binding-db", "orders-db")]
    [InlineData("db--main", "a-b", "binding-db--main", "orders-db--main", "binding-a-b", "orders-a-b")]
    public void Kustomize_BindingNamesKubernetesRejects_GetTheirOwnVolumeAndSecretNames(string first, string second, string firstVolume, string firstSecret, string secondVolume, string secondSecret)
    {
        var mounts = AcceptedBindingMounts($$"""
            { "{{first}}": { "type": "connection:relational" }, "{{second}}": { "type": "cache:distributed" } }
            """);

        // 连续的连字符在 Kubernetes 里合法，原样保留；只改不以字母数字结尾的，并让着能原样用的
        Assert.Equal((firstVolume, firstSecret), mounts[first]);
        Assert.Equal((secondVolume, secondSecret), mounts[second]);
    }

    [Theory]
    [InlineData(55)]
    [InlineData(56)]
    [InlineData(246)]
    [InlineData(247)]
    [InlineData(400)]
    public void Kustomize_LongBindingNames_AreCutToTheLengthKubernetesAccepts(int length)
    {
        // 只差最后一个字母：截短之后会重名
        var first = new string('a', length - 1) + "x";
        var second = new string('a', length - 1) + "y";
        var mounts = AcceptedBindingMounts($$"""
            { "{{first}}": { "type": "connection:relational" }, "{{second}}": { "type": "cache:distributed" } }
            """);

        // 卷名最长 63、Secret 名最长 253，放得下的都不改
        Assert.Equal(length <= 55, mounts[first].Volume == "binding-" + first);
        Assert.Equal(length <= 246, mounts[second].Secret == "orders-" + second);
    }

    [Fact]
    public void Kustomize_RewrittenSecretNames_GiveWayToTheOnesTheManifestSets()
    {
        var mounts = AcceptedBindingMounts("""
            {
              "db-": { "type": "connection:relational" },
              "cache-": { "type": "cache:distributed", "secret": "shared" },
              "queue": { "type": "queue", "secret": "orders-db" }
            }
            """);

        // 清单指定的名字不动；改写出来的不会指到别的绑定的 Secret 上
        Assert.Equal("orders-db-2", mounts["db-"].Secret);
        Assert.Equal(("binding-cache", "shared"), mounts["cache-"]);
        Assert.Equal("orders-db", mounts["queue"].Secret);
    }

    [Theory]
    [InlineData("1.2.0", "1.2.0")]
    [InlineData("2026.12_rc.1-x", "2026.12_rc.1-x")]
    [InlineData("1.0-", "1.0")]
    [InlineData("_internal.", "internal")]
    [InlineData("___", "")]
    [InlineData("feature-some-long-branch-a-0123456789012345678901234567890123456", "feature-some-long-branch-a-012345678901234567890123456789012345")]
    [InlineData("feature-some-long-branch-a-01234567890123456789012345678901234-0123456", "feature-some-long-branch-a-01234567890123456789012345678901234")]
    [InlineData("1.2.0@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", "1.2.0-sha256-0123456789abcdef0123456789abcdef0123456789abcdef01")]
    public void Kustomize_VersionLabel_IsWhatKubernetesAccepts_AndTheImageKeepsItsTag(string tag, string label)
    {
        using var fixture = new ManifestFixture($$"""{ "name": "orders", "project": "Orders.csproj", "image": { "tag": "{{tag}}" } }""");
        var (_, files) = Generate(fixture, PackKinds.Kustomize);

        // Deployment 自己、它的 Pod 模板与 Service 各有一份
        var labels = VersionLabel().Matches(files["kustomize/deployment.yaml"] + files["kustomize/service.yaml"]).Select(static match => match.Groups["value"].Value.Trim('"')).ToList();
        Assert.Equal([label, label, label], labels);
        // 空的标签值也合法；其余最长 63 个字符，首尾是字母或数字
        Assert.Matches("^([A-Za-z0-9]([A-Za-z0-9._-]{0,61}[A-Za-z0-9])?)?$", label);
        // 拉镜像用的是原来的标签
        Assert.Contains("image: orders:" + tag + "\n", files["kustomize/deployment.yaml"], StringComparison.Ordinal);
        Assert.Contains("newTag: " + YamlText.Scalar(tag) + "\n", files["kustomize/kustomization.yaml"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("app settings.json", "b.json", "app-settings.json", "b.json")]
    [InlineData("配置.json", "设置.json", "-.json-2", "-.json")]
    [InlineData("app settings.json", "app-settings.json", "app-settings.json-2", "app-settings.json")]
    [InlineData("a  (1).json", "a@b.json", "a-1-.json", "a-b.json")]
    public void Kustomize_ConfigFilesKubernetesRejectsAsKeys_GetTheirOwnKey_AndKeepTheirFileName(string first, string second, string firstKey, string secondKey)
    {
        using var fixture = new ManifestFixture($$"""{ "name": "orders", "project": "Orders.csproj", "config": { "files": ["{{first}}", "{{second}}"] } }""");
        File.WriteAllText(Path.Combine(fixture.Directory, first), "{ \"Order\": 1 }");
        File.WriteAllText(Path.Combine(fixture.Directory, second), "{ \"Order\": 2 }");
        var (_, files) = Generate(fixture, PackKinds.Kustomize);

        // 内容跟着键走，挂载出来仍是原来的文件名：宿主按文件名排先后，改了名覆盖次序就变了
        Assert.Equal([(firstKey, "{ \"Order\": 1 }"), (secondKey, "{ \"Order\": 2 }")], ConfigMapEntry().Matches(files["kustomize/configmap.yaml"]).Select(static match => (match.Groups["key"].Value, match.Groups["content"].Value)));
        Assert.Equal([(firstKey, first), (secondKey, second)], ConfigItem().Matches(files["kustomize/deployment.yaml"]).Select(static match => (match.Groups["key"].Value, match.Groups["path"].Value)));
        Assert.All(ConfigMapEntry().Matches(files["kustomize/configmap.yaml"]), static match => Assert.Matches("^[-._a-zA-Z0-9]{1,253}$", match.Groups["key"].Value));
    }

    [Theory]
    [InlineData(253, false)]
    [InlineData(254, true)]
    public void Kustomize_LongConfigFileNames_AreCutToTheLengthKubernetesAccepts(int length, bool rewritten)
    {
        var name = new string('a', length - ".json".Length) + ".json";
        using var fixture = new ManifestFixture($$"""{ "name": "orders", "project": "Orders.csproj", "config": { "files": ["{{name}}"] } }""");
        var (_, files) = Generate(fixture, PackKinds.Kustomize);

        var key = Assert.Single(ConfigMapEntry().Matches(files["kustomize/configmap.yaml"])).Groups["key"].Value;
        Assert.Equal(name[..253], key);
        Assert.Equal(rewritten, files["kustomize/deployment.yaml"].Contains("items:", StringComparison.Ordinal));
    }

    [Fact]
    public void Kustomize_AConfigFileListedTwice_IsOneKey()
    {
        using var fixture = new ManifestFixture("""{ "name": "orders", "project": "Orders.csproj", "config": { "files": ["a.json", "a.json", "b.json"] } }""");
        var (_, files) = Generate(fixture, PackKinds.Kustomize);

        Assert.Equal(["a.json", "b.json"], ConfigMapEntry().Matches(files["kustomize/configmap.yaml"]).Select(static match => match.Groups["key"].Value));
        // 文件名都能当键时整个 ConfigMap 挂上去，不逐个列
        Assert.DoesNotContain("items:", files["kustomize/deployment.yaml"], StringComparison.Ordinal);
    }

    /// <summary>
    /// ConfigMap 里的一个键与它的单行内容
    /// </summary>
    /// <returns>匹配 <c>data</c> 一项的正则</returns>
    [GeneratedRegex("\\n  \"?(?<key>[^\"\\n:]+)\"?: \\|\\n    (?<content>[^\\n]*)")]
    private static partial Regex ConfigMapEntry();

    /// <summary>
    /// 配置卷里的一项：键与挂载出来的文件名
    /// </summary>
    /// <returns>匹配 <c>items</c> 一项的正则</returns>
    [GeneratedRegex("- key: \"?(?<key>[^\"\\n]+)\"?\\n +path: \"?(?<path>[^\"\\n]+)")]
    private static partial Regex ConfigItem();

    /// <summary>
    /// 版本标签的值
    /// </summary>
    /// <returns>匹配 <c>app.kubernetes.io/version</c> 的正则</returns>
    [GeneratedRegex("app\\.kubernetes\\.io/version: (?<value>\\S+)")]
    private static partial Regex VersionLabel();

    /// <summary>
    /// 生成 Kustomize 产物，断言绑定的卷名与 Secret 名 Kubernetes 都接受，并取出它们
    /// </summary>
    /// <param name="bindings">清单的 <c>bindings</c>，JSON 对象</param>
    /// <returns>绑定名到卷名与 Secret 名的映射</returns>
    private static Dictionary<string, (string Volume, string Secret)> AcceptedBindingMounts(string bindings)
    {
        using var fixture = new ManifestFixture($$"""{ "name": "orders", "project": "Orders.csproj", "bindings": {{bindings}} }""");
        var (_, files) = Generate(fixture, PackKinds.Kustomize);
        var deployment = files["kustomize/deployment.yaml"];
        var secrets = BindingVolume().Matches(deployment).ToDictionary(static match => match.Groups["volume"].Value, static match => match.Groups["secret"].Value, StringComparer.Ordinal);
        var mounts = BindingMount().Matches(deployment).ToDictionary(static match => match.Groups["binding"].Value, match => (match.Groups["volume"].Value, secrets[match.Groups["volume"].Value]), StringComparer.Ordinal);

        Assert.Equal(secrets.Count, mounts.Count);
        Assert.All(secrets, static pair =>
        {
            // 卷名是 DNS 标签，Secret 名是 DNS 子域名
            Assert.Matches("^[a-z0-9]([-a-z0-9]{0,61}[a-z0-9])?$", pair.Key);
            Assert.Matches("^[a-z0-9]([-a-z0-9]{0,251}[a-z0-9])?$", pair.Value);
        });
        // 样板建出来的就是 Deployment 要挂的那几个
        Assert.Equal(
            secrets.Values.Order(StringComparer.Ordinal),
            SecretName().Matches(files["kustomize/bindings.example.yaml"]).Select(static match => match.Groups["name"].Value).Order(StringComparer.Ordinal));
        return mounts;
    }

    /// <summary>
    /// Deployment 里绑定的挂载点：卷名与以绑定名命名的目录
    /// </summary>
    /// <returns>匹配挂载点的正则</returns>
    [GeneratedRegex("- name: (?<volume>binding-\\S+)\\n +mountPath: /bindings/(?<binding>\\S+)")]
    private static partial Regex BindingMount();

    /// <summary>
    /// Deployment 里绑定的卷：卷名与 Secret 名
    /// </summary>
    /// <returns>匹配卷声明的正则</returns>
    [GeneratedRegex("- name: (?<volume>binding-\\S+)\\n +secret:\\n +secretName: (?<secret>\\S+)")]
    private static partial Regex BindingVolume();

    /// <summary>
    /// 绑定 Secret 样板里的名字
    /// </summary>
    /// <returns>匹配 <c>metadata.name</c> 的正则</returns>
    [GeneratedRegex("metadata:\\n +name: (?<name>\\S+)")]
    private static partial Regex SecretName();

    [Fact]
    public void Aspire_RegistersProjectWithResourcesAndBindingEnvironment()
    {
        using var fixture = new ManifestFixture();
        var (_, files) = Generate(fixture, PackKinds.Aspire);
        var aspire = files["aspire/XiHanAppHost.g.cs"];

        Assert.Contains("// 需要的包：Aspire.Hosting.PostgreSQL、Aspire.Hosting.RabbitMQ、Aspire.Hosting.Redis", aspire, StringComparison.Ordinal);
        Assert.Contains("public static IResourceBuilder<ProjectResource> AddOrders(this IDistributedApplicationBuilder builder)", aspire, StringComparison.Ordinal);
        // 数据库资源有自己的名字，库名仍是应用名：与应用项目同名的话 AppHost 一启动就抛异常
        Assert.Contains("var db = builder.AddPostgres(\"db\").AddDatabase(\"db-database\", \"orders\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var cache = builder.AddRedis(\"cache\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var queue = builder.AddRabbitMQ(\"queue\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var blob = builder.AddContainer(\"blob\", \"rustfs/rustfs\", \"1.0.7\").WithEnvironment(\"RUSTFS_ACCESS_KEY\", \"xihan\").WithEnvironment(\"RUSTFS_SECRET_KEY\", \"xihanxihan\").WithHttpEndpoint(port: 9000, targetPort: 9000, name: \"api\");\n", aspire, StringComparison.Ordinal);
        Assert.DoesNotContain("minio", aspire, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("builder.AddProject<Projects.Orders>(\"orders\")", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithHttpEndpoint(port: 8080, name: \"http\")", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEndpoint(port: 8081, scheme: \"http\", name: \"grpc\")", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithReplicas(2)", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEnvironment(\"XiHan__Bindings__db__type\", \"connection:relational\")", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEnvironment(\"XiHan__Bindings__db__value\", db)\n            .WithReference(db)", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEnvironment(\"XiHan__Bindings__blob__value\", blob.GetEndpoint(\"api\"))\n            .WithEnvironment(\"XiHan__Bindings__blob__accessKey\", \"xihan\")\n            .WithEnvironment(\"XiHan__Bindings__blob__secretKey\", \"xihanxihan\")\n", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEnvironment(\"OTEL_SERVICE_NAME\", \"orders\")", aspire, StringComparison.Ordinal);
    }

    /// <summary>
    /// 绑定名与生成的代码或服务撞名的清单
    /// </summary>
    private const string ClashingNamesManifest = """
        {
          "name": "orders",
          "project": "Orders.csproj",
          "bindings": {
            "app": { "type": "cache:distributed" },
            "app-2": { "type": "cache:distributed" },
            "builder": { "type": "queue" },
            "event": { "type": "queue" },
            "a-b": { "type": "queue" },
            "a--b": { "type": "queue" }
          },
          "environment": { "TEXT": "a\"b\\c\nd" }
        }
        """;

    [Fact]
    public void Aspire_BindingNamesThatClashWithTheGeneratedCode_GetTheirOwnVariables()
    {
        using var fixture = new ManifestFixture(ClashingNamesManifest);
        var (_, files) = Generate(fixture, PackKinds.Aspire);
        var aspire = files["aspire/XiHanAppHost.g.cs"];

        // 变量名避开方法里已有的 app、builder 与 C# 关键字，互相之间也不重复；资源名仍是绑定名，Aspire 不认的 a--b 换一个
        Assert.Contains("var app2 = builder.AddRedis(\"app\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var app22 = builder.AddRedis(\"app-2\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var builder2 = builder.AddRabbitMQ(\"builder\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var event2 = builder.AddRabbitMQ(\"event\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var aB = builder.AddRabbitMQ(\"a-b-2\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var aB2 = builder.AddRabbitMQ(\"a-b\");", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEnvironment(\"XiHan__Bindings__app__value\", app2)\n            .WithReference(app2)", aspire, StringComparison.Ordinal);
        // 字符串字面量里的换行也要转义，否则生成的代码编译不过
        Assert.Contains(".WithEnvironment(\"TEXT\", \"a\\\"b\\\\c\\u000Ad\")", aspire, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("orders", "db", "db-2")]
    [InlineData("orders", "db", "db-database")]
    [InlineData("db-database", "db", "reports")]
    [InlineData("db", "db", "db-2")]
    public void Aspire_ResourceNamesAreUnique(string name, string relational, string other)
    {
        using var fixture = new ManifestFixture($$"""
            {
              "name": "{{name}}",
              "project": "Orders.csproj",
              "bindings": {
                "{{relational}}": { "type": "connection:relational" },
                "{{other}}": { "type": "cache:distributed" },
                "reporting": { "type": "connection:relational" }
              }
            }
            """);
        var aspire = Generate(fixture, PackKinds.Aspire).Files["aspire/XiHanAppHost.g.cs"];

        // 应用保留清单里的名字，库名总是应用名
        Assert.Equal(6, AcceptedResourceNames(aspire).Count);
        Assert.Contains($"builder.AddProject<Projects.Orders>(\"{name}\")", aspire, StringComparison.Ordinal);
        Assert.Equal(2, aspire.Split($", \"{name}\");").Length - 1);
    }

    [Theory]
    [InlineData("orders", "db--main", "cache-", "e---v--", new[] { "db-main", "db-main-database", "cache", "e-v", "orders" })]
    [InlineData("orders", "a--b", "a-b", "a-b-", new[] { "a-b-2", "a-b-database", "a-b", "a-b-3", "orders" })]
    [InlineData("orders", "db-", "db-database", "orders--", new[] { "db", "db-database-2", "db-database", "orders-2", "orders" })]
    [InlineData("my--app", "db", "cache", "events", new[] { "db", "db-database", "cache", "events", "my-app" })]
    [InlineData("my--app", "my--app", "my-app", "events", new[] { "my-app-3", "my-app-database", "my-app", "events", "my-app-2" })]
    public void Aspire_NamesAspireRejects_AreRewritten_AndGiveWayToTheOthers(string name, string relational, string cache, string stream, string[] expected)
    {
        var aspire = AspireOf(name, relational, cache, stream);

        // 依次是数据库服务器、数据库、缓存、消息流与应用；能原样用的名字都不变
        Assert.Equal(expected.Order(StringComparer.Ordinal), AcceptedResourceNames(aspire).Order(StringComparer.Ordinal));
        Assert.Contains($".AddPostgres(\"{expected[0]}\").AddDatabase(\"{expected[1]}\", \"{name}\");", aspire, StringComparison.Ordinal);
        Assert.Contains($".AddRedis(\"{expected[2]}\");", aspire, StringComparison.Ordinal);
        Assert.Contains($".AddKafka(\"{expected[3]}\");", aspire, StringComparison.Ordinal);
        Assert.Contains($".AddProject<Projects.Orders>(\"{expected[4]}\")", aspire, StringComparison.Ordinal);
        // 应用读的环境变量仍按绑定名，不跟着资源改名
        Assert.All(new[] { relational, cache, stream }, binding => Assert.Contains($"\"XiHan__Bindings__{binding}__value\"", aspire, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(55, "")]
    [InlineData(56, "")]
    [InlineData(64, "")]
    [InlineData(65, "")]
    [InlineData(200, "")]
    [InlineData(54, "-tail")]
    [InlineData(63, "-tail")]
    public void Aspire_LongBindingNames_AreCutToTheLengthAspireAccepts(int length, string tail)
    {
        // 三个名字只差最后一个字母：截短之后会重名
        var bindings = "xyz".Select(last => new string('a', length - 1) + (tail.Length > 0 ? "a" + tail : string.Empty) + last).ToList();
        var aspire = AspireOf("orders", bindings[0], bindings[1], bindings[2]);

        Assert.Equal(5, AcceptedResourceNames(aspire).Count);
        // 消息流没有另建口令参数，64 个字符以内的名字原样用；另两个要给口令参数的后缀留出位置
        Assert.Equal(bindings[0].Length <= 55, aspire.Contains($".AddPostgres(\"{bindings[0]}\")", StringComparison.Ordinal));
        Assert.Equal(bindings[1].Length <= 55, aspire.Contains($".AddRedis(\"{bindings[1]}\")", StringComparison.Ordinal));
        Assert.Equal(bindings[2].Length <= 64, aspire.Contains($".AddKafka(\"{bindings[2]}\")", StringComparison.Ordinal));
    }

    /// <summary>
    /// 为带一个关系库、一个缓存与一个消息流绑定的清单生成 Aspire 代码
    /// </summary>
    /// <param name="name">应用名</param>
    /// <param name="relational">关系库的绑定名</param>
    /// <param name="cache">缓存的绑定名</param>
    /// <param name="stream">消息流的绑定名</param>
    /// <returns>生成的 C# 代码</returns>
    private static string AspireOf(string name, string relational, string cache, string stream)
    {
        using var fixture = new ManifestFixture($$"""
            {
              "name": "{{name}}",
              "project": "Orders.csproj",
              "bindings": {
                "{{relational}}": { "type": "connection:relational" },
                "{{cache}}": { "type": "cache:distributed" },
                "{{stream}}": { "type": "stream" }
              }
            }
            """);
        return Generate(fixture, PackKinds.Aspire).Files["aspire/XiHanAppHost.g.cs"];
    }

    /// <summary>
    /// 断言生成的代码里的资源名 Aspire 都接受，并取出它们
    /// </summary>
    /// <remarks>
    /// 照 Aspire 的 <c>ModelName.ValidateName</c> 与 <c>AddResource</c>：字母开头，只有字母、数字与不连续、不在结尾的连字符，最长 64，不分大小写不重复
    /// </remarks>
    /// <param name="aspire">生成的 C# 代码</param>
    /// <returns>全部资源名，按出现的次序</returns>
    private static List<string> AcceptedResourceNames(string aspire)
    {
        var names = new List<string>();
        foreach (Match call in ResourceCall().Matches(aspire))
        {
            var name = call.Groups["name"].Value;
            Assert.Matches("^[A-Za-z][A-Za-z0-9]*(-[A-Za-z0-9]+)*$", name);
            // 这三种服务器由 Aspire 另建名为 <资源名>-password 的参数，它的名字也要过同样的校验
            var longest = call.Groups["kind"].Value is "Postgres" or "Redis" or "RabbitMQ" ? name + "-password" : name;
            Assert.InRange(longest.Length, 1, 64);
            names.Add(name);
        }

        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        return names;
    }

    /// <summary>
    /// 生成的代码里添加资源的调用，第一个参数是资源名
    /// </summary>
    /// <returns>匹配调用的正则</returns>
    [GeneratedRegex("\\.Add(?<kind>Postgres|Database|Redis|RabbitMQ|Kafka|Container|Project)(?:<[^>]+>)?\\(\"(?<name>[^\"]+)\"")]
    private static partial Regex ResourceCall();

    [Fact]
    public void Compose_ABindingNamedApp_DoesNotReplaceTheApplicationService()
    {
        using var fixture = new ManifestFixture(ClashingNamesManifest);
        var (_, files) = Generate(fixture, PackKinds.Compose);
        var compose = files["compose.yaml"];

        // 依赖的主机名就是绑定名，让名的是应用自己的服务
        Assert.Contains("services:\n  app-host:\n    build:", compose, StringComparison.Ordinal);
        Assert.Contains("\n  app:\n    image: redis:8-alpine", compose, StringComparison.Ordinal);
        Assert.Contains("XiHan__Bindings__app__value: app:6379", compose, StringComparison.Ordinal);
    }

    /// <summary>
    /// 用到 Kafka 与 Nacos 两种绑定的清单
    /// </summary>
    private const string StreamAndRemoteConfigurationManifest = """
        {
          "name": "events",
          "project": "Orders.csproj",
          "bindings": {
            "stream": { "type": "stream" },
            "nacos": { "type": "configuration:remote" }
          }
        }
        """;

    [Fact]
    public void Compose_StreamAndRemoteConfiguration_RunSingleNodeKraftAndStandaloneNacos()
    {
        using var fixture = new ManifestFixture(StreamAndRemoteConfigurationManifest);
        var compose = Generate(fixture, PackKinds.Compose).Files["compose.yaml"];

        // 快照：依赖服务按绑定名排序；值的形式与 Kafka（引导地址）和 Nacos（服务地址 URL）读取绑定主值的方式一致
        Assert.Equal(
            """
            # 由 xihan pack 生成：本地联调用，绑定的依赖以容器提供。
            name: events
            services:
              app:
                build:
                  context: ..
                  dockerfile: deploy/Dockerfile
                image: events:latest
                ports:
                  - "8080:8080"
                stop_grace_period: 30s
                healthcheck:
                  test: ["CMD", "dotnet", "/xihan/healthprobe/XiHanHealthProbe.dll", "8080", "/health/ready"]
                  interval: 10s
                  timeout: 2s
                  start_period: 60s
                environment:
                  XiHan__Bindings__nacos__type: configuration:remote
                  XiHan__Bindings__nacos__value: http://nacos:8848
                  XiHan__Bindings__stream__type: stream
                  XiHan__Bindings__stream__value: stream:9092
                depends_on:
                  nacos:
                    condition: service_healthy
                  stream:
                    condition: service_healthy
              nacos:
                image: nacos/nacos-server:v3.3.1
                environment:
                  MODE: standalone
                  NACOS_AUTH_ENABLE: "false"
                  NACOS_AUTH_ADMIN_ENABLE: "false"
                  NACOS_AUTH_CONSOLE_ENABLE: "false"
                  NACOS_AUTH_TOKEN: eGloYW4tbG9jYWwtbmFjb3MtYXV0aC10b2tlbi0wMTIzNDU2Nzg5
                  NACOS_AUTH_IDENTITY_KEY: xihan
                  NACOS_AUTH_IDENTITY_VALUE: xihan
                healthcheck:
                  test: ["CMD", "curl", "-fs", "http://localhost:8848/nacos/v3/admin/core/state/readiness"]
                  interval: 10s
                  start_period: 60s
                volumes:
                  - nacos-data:/home/nacos/data
              stream:
                image: apache/kafka:4.4.0
                environment:
                  KAFKA_NODE_ID: "1"
                  KAFKA_PROCESS_ROLES: "broker,controller"
                  KAFKA_LISTENERS: "PLAINTEXT://:9092,CONTROLLER://:9093"
                  KAFKA_ADVERTISED_LISTENERS: PLAINTEXT://stream:9092
                  KAFKA_CONTROLLER_LISTENER_NAMES: CONTROLLER
                  KAFKA_LISTENER_SECURITY_PROTOCOL_MAP: "CONTROLLER:PLAINTEXT,PLAINTEXT:PLAINTEXT"
                  KAFKA_CONTROLLER_QUORUM_VOTERS: 1@localhost:9093
                  KAFKA_OFFSETS_TOPIC_REPLICATION_FACTOR: "1"
                  KAFKA_TRANSACTION_STATE_LOG_REPLICATION_FACTOR: "1"
                  KAFKA_TRANSACTION_STATE_LOG_MIN_ISR: "1"
                  KAFKA_GROUP_INITIAL_REBALANCE_DELAY_MS: "0"
                healthcheck:
                  test: ["CMD", "/opt/kafka/bin/kafka-broker-api-versions.sh", "--bootstrap-server", "localhost:9092"]
                  interval: 10s
                  start_period: 30s
            volumes:
              nacos-data: {}

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            compose);
    }

    [Fact]
    public void Aspire_StreamAndRemoteConfiguration_AddKafkaAndAPinnedNacosContainer()
    {
        using var fixture = new ManifestFixture(StreamAndRemoteConfigurationManifest);
        var aspire = Generate(fixture, PackKinds.Aspire).Files["aspire/XiHanAppHost.g.cs"];

        Assert.Contains("// 需要的包：Aspire.Hosting.Kafka\n", aspire, StringComparison.Ordinal);
        Assert.Contains("var stream = builder.AddKafka(\"stream\");", aspire, StringComparison.Ordinal);
        Assert.Contains("var nacos = builder.AddContainer(\"nacos\", \"nacos/nacos-server\", \"v3.3.1\").WithEnvironment(\"MODE\", \"standalone\").WithEnvironment(\"NACOS_AUTH_ENABLE\", \"false\").WithEnvironment(\"NACOS_AUTH_ADMIN_ENABLE\", \"false\").WithEnvironment(\"NACOS_AUTH_CONSOLE_ENABLE\", \"false\").WithEnvironment(\"NACOS_AUTH_TOKEN\", \"eGloYW4tbG9jYWwtbmFjb3MtYXV0aC10b2tlbi0wMTIzNDU2Nzg5\").WithEnvironment(\"NACOS_AUTH_IDENTITY_KEY\", \"xihan\").WithEnvironment(\"NACOS_AUTH_IDENTITY_VALUE\", \"xihan\").WithHttpEndpoint(port: 8848, targetPort: 8848, name: \"http\");", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEnvironment(\"XiHan__Bindings__nacos__type\", \"configuration:remote\")\n            .WithEnvironment(\"XiHan__Bindings__nacos__value\", nacos.GetEndpoint(\"http\"))\n", aspire, StringComparison.Ordinal);
        Assert.Contains(".WithEnvironment(\"XiHan__Bindings__stream__type\", \"stream\")\n            .WithEnvironment(\"XiHan__Bindings__stream__value\", stream)\n            .WithReference(stream)\n", aspire, StringComparison.Ordinal);
        Assert.DoesNotContain(".WithReference(nacos)", aspire, StringComparison.Ordinal);
    }

    [Fact]
    public void Kustomize_StreamAndRemoteConfiguration_MountOneSecretPerBinding()
    {
        using var fixture = new ManifestFixture(StreamAndRemoteConfigurationManifest);
        var files = Generate(fixture, PackKinds.Kustomize).Files;

        var deployment = files["kustomize/deployment.yaml"];
        Assert.Contains("mountPath: /bindings/nacos\n              readOnly: true", deployment, StringComparison.Ordinal);
        Assert.Contains("mountPath: /bindings/stream\n              readOnly: true", deployment, StringComparison.Ordinal);
        Assert.Contains("secretName: events-nacos", deployment, StringComparison.Ordinal);
        Assert.Contains("secretName: events-stream", deployment, StringComparison.Ordinal);
        var secrets = files["kustomize/bindings.example.yaml"];
        Assert.Contains("name: events-nacos\nstringData:\n  type: configuration:remote\n", secrets, StringComparison.Ordinal);
        Assert.Contains("name: events-stream\nstringData:\n  type: stream\n", secrets, StringComparison.Ordinal);
        Assert.Contains("  # username: <nacos username>\n  # password: <nacos password>\n", secrets, StringComparison.Ordinal);
        Assert.Contains("  # security.protocol: <stream security.protocol>\n  # sasl.mechanism: <stream sasl.mechanism>\n  # sasl.username: <stream sasl.username>\n  # sasl.password: <stream sasl.password>\n", secrets, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WriteAsync_WritesLfUtf8FilesIntoNestedDirectories()
    {
        using var fixture = new ManifestFixture();
        var (manifest, _) = Generate(fixture);
        var outputs = Packager.Generate(manifest, fixture.Directory, fixture.OutputDirectory, PackKinds.All);
        await Packager.WriteAsync(outputs, fixture.OutputDirectory, CancellationToken.None);

        Assert.Equal(12, outputs.Count);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(fixture.OutputDirectory, "kustomize", "deployment.yaml"));
        Assert.DoesNotContain((byte)'\r', bytes);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        Assert.True(File.Exists(Path.Combine(fixture.OutputDirectory, "aspire", "XiHanAppHost.g.cs")));
    }
}
