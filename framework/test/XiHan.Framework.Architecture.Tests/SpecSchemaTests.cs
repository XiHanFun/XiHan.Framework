// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using XiHan.Framework.Architecture.Tests.Model;
using XiHan.Framework.Testing.Workspace;

namespace XiHan.Framework.Architecture.Tests;

/// <summary>
/// 规范的两份 JSON Schema 与正文、向量一致
/// </summary>
/// <remarks>
/// 清单 Schema 对照 RFC-0002 的读取步骤（ADR-0242），应用清单 Schema 对照 <c>packaging/app-manifest.md</c>（ADR-0276）。这些检查原来在规范仓库的 <c>tools/speccheck</c>（ADR-0404）
/// </remarks>
public sealed class SpecSchemaTests
{
    /// <summary>
    /// 清单 Schema，相对规范根目录
    /// </summary>
    private const string ManifestSchema = "manifest/manifest.schema.json";

    /// <summary>
    /// 应用清单 Schema，相对规范根目录
    /// </summary>
    private const string AppSchema = "packaging/app.schema.json";

    /// <summary>
    /// 正文允许的应用清单，Schema 必须放行：说明与 JSON 文本
    /// </summary>
    public static TheoryData<string, string> AcceptedApps { get; } = new()
    {
        { "only the required members", """{"name":"orders","project":"src/Orders/Orders.csproj"}""" },
        { "a one-letter name", """{"name":"a","project":"a.csproj"}""" },
        { "a 63-character name ending with a digit", """{"name":"a23456789012345678901234567890123456789012345678901234567890123","project":"a.csproj"}""" },
        { "a name with inner hyphens", """{"name":"orders-api-v2","project":"a.csproj"}""" },
        {
            "every member",
            """
            {
                "$schema": "https://spec.xihanfun.com/packaging/app.v1.json",
                "name": "orders",
                "project": "src/Orders/Orders.csproj",
                "profile": "full",
                "build": {"context": "."},
                "image": {"repository": "registry.example.com/shop/orders", "tag": "1.2.3", "aot": true},
                "ports": {"http": 8080, "grpc": 8081},
                "bindings": {
                    "orders-db": {"type": "connection:relational", "secret": "orders-db"},
                    "cache": {"type": "cache:distributed"},
                    "jobs": {"type": "queue"},
                    "files": {"type": "blob"},
                    "events": {"type": "stream"},
                    "nacos": {"type": "configuration:remote"}
                },
                "config": {"mountPath": "/etc/xihan", "files": ["appsettings.Production.json"]},
                "probes": {"startupSeconds": 60, "periodSeconds": 10, "timeoutSeconds": 2},
                "shutdown": {"graceSeconds": 30},
                "resources": {"requests": {"cpu": "500m", "memory": "512Mi"}, "limits": {"cpu": "1", "memory": "1Gi"}},
                "replicas": 2,
                "scaling": {"min": 2, "max": 5, "cpuPercent": 70},
                "leader": {"lease": "orders-leader"},
                "environment": {"ASPNETCORE_ENVIRONMENT": "Production", "_flag": "1"}
            }
            """
        },
    };

    /// <summary>
    /// 正文禁止、Schema 也必须拒绝的写法：每条只犯一处，其余照最小的清单
    /// </summary>
    public static TheoryData<string, string> RejectedApps { get; } = new()
    {
        // name：^[a-z][a-z0-9-]{0,62}$，不以 - 结尾
        { "name missing", """{"project":"a.csproj"}""" },
        { "name ending with a hyphen", """{"name":"orders-","project":"a.csproj"}""" },
        { "name of 63 characters ending with a hyphen", """{"name":"a2345678901234567890123456789012345678901234567890123456789012-","project":"a.csproj"}""" },
        { "name of 64 characters", """{"name":"a234567890123456789012345678901234567890123456789012345678901234","project":"a.csproj"}""" },
        { "name starting with a digit", """{"name":"1orders","project":"a.csproj"}""" },
        { "name starting with a hyphen", """{"name":"-orders","project":"a.csproj"}""" },
        { "name in upper case", """{"name":"Orders","project":"a.csproj"}""" },
        { "name with an underscore", """{"name":"orders_api","project":"a.csproj"}""" },
        { "name with a dot", """{"name":"orders.api","project":"a.csproj"}""" },
        { "empty name", """{"name":"","project":"a.csproj"}""" },
        { "name with a trailing newline", """{"name":"orders\n","project":"a.csproj"}""" },
        // project 与 build.context
        { "project missing", """{"name":"orders"}""" },
        { "empty project", """{"name":"orders","project":""}""" },
        { "empty build context", """{"name":"orders","project":"a.csproj","build":{"context":""}}""" },
        // profile
        { "unknown profile", """{"name":"orders","project":"a.csproj","profile":"tiny"}""" },
        { "profile in upper case", """{"name":"orders","project":"a.csproj","profile":"Standard"}""" },
        // image
        { "empty image repository", """{"name":"orders","project":"a.csproj","image":{"repository":""}}""" },
        { "empty image tag", """{"name":"orders","project":"a.csproj","image":{"tag":""}}""" },
        { "aot as text", """{"name":"orders","project":"a.csproj","image":{"aot":"true"}}""" },
        // ports：1–65535
        { "http port 0", """{"name":"orders","project":"a.csproj","ports":{"http":0}}""" },
        { "http port 65536", """{"name":"orders","project":"a.csproj","ports":{"http":65536}}""" },
        { "grpc port 0", """{"name":"orders","project":"a.csproj","ports":{"grpc":0}}""" },
        { "grpc port 65536", """{"name":"orders","project":"a.csproj","ports":{"grpc":65536}}""" },
        { "fractional port", """{"name":"orders","project":"a.csproj","ports":{"http":8080.5}}""" },
        // bindings：名字 ^[a-z][a-z0-9-]*$，type 六选一且必填，secret 是 DNS 标签
        { "binding name in upper case", """{"name":"orders","project":"a.csproj","bindings":{"Db":{"type":"queue"}}}""" },
        { "binding name starting with a digit", """{"name":"orders","project":"a.csproj","bindings":{"1db":{"type":"queue"}}}""" },
        { "binding without a type", """{"name":"orders","project":"a.csproj","bindings":{"db":{}}}""" },
        { "unknown binding type", """{"name":"orders","project":"a.csproj","bindings":{"db":{"type":"connection:document"}}}""" },
        { "binding secret ending with a hyphen", """{"name":"orders","project":"a.csproj","bindings":{"db":{"type":"queue","secret":"orders-db-"}}}""" },
        { "binding secret in upper case", """{"name":"orders","project":"a.csproj","bindings":{"db":{"type":"queue","secret":"OrdersDb"}}}""" },
        { "binding secret with a dot", """{"name":"orders","project":"a.csproj","bindings":{"db":{"type":"queue","secret":"orders.db"}}}""" },
        // config：mountPath 是绝对路径，files 是不带目录分隔符的文件名
        { "relative mount path", """{"name":"orders","project":"a.csproj","config":{"mountPath":"etc/xihan"}}""" },
        { "config file with a slash", """{"name":"orders","project":"a.csproj","config":{"files":["conf/appsettings.json"]}}""" },
        { "config file with a backslash", """{"name":"orders","project":"a.csproj","config":{"files":["conf\\appsettings.json"]}}""" },
        { "empty config file name", """{"name":"orders","project":"a.csproj","config":{"files":[""]}}""" },
        // probes 与 shutdown：都至少 1
        { "period of 0 seconds", """{"name":"orders","project":"a.csproj","probes":{"periodSeconds":0}}""" },
        { "timeout of 0 seconds", """{"name":"orders","project":"a.csproj","probes":{"timeoutSeconds":0}}""" },
        { "startup of 0 seconds", """{"name":"orders","project":"a.csproj","probes":{"startupSeconds":0}}""" },
        { "grace of 0 seconds", """{"name":"orders","project":"a.csproj","shutdown":{"graceSeconds":0}}""" },
        // resources：cpu 与 memory 是 k8s 数量
        { "cpu that is not a quantity", """{"name":"orders","project":"a.csproj","resources":{"requests":{"cpu":"half"}}}""" },
        { "memory with an unknown suffix", """{"name":"orders","project":"a.csproj","resources":{"limits":{"memory":"512MB"}}}""" },
        // replicas 与 scaling
        { "0 replicas", """{"name":"orders","project":"a.csproj","replicas":0}""" },
        { "scaling min of 0", """{"name":"orders","project":"a.csproj","scaling":{"min":0,"max":3}}""" },
        { "cpu percent of 0", """{"name":"orders","project":"a.csproj","scaling":{"min":1,"max":3,"cpuPercent":0}}""" },
        { "cpu percent of 101", """{"name":"orders","project":"a.csproj","scaling":{"min":1,"max":3,"cpuPercent":101}}""" },
        // leader.lease：DNS 标签
        { "lease ending with a hyphen", """{"name":"orders","project":"a.csproj","leader":{"lease":"orders-leader-"}}""" },
        { "lease in upper case", """{"name":"orders","project":"a.csproj","leader":{"lease":"OrdersLeader"}}""" },
        { "lease of 64 characters", """{"name":"orders","project":"a.csproj","leader":{"lease":"a234567890123456789012345678901234567890123456789012345678901234"}}""" },
        // environment：键 ^[A-Za-z_][A-Za-z0-9_]*$，值是字符串
        { "environment key starting with a digit", """{"name":"orders","project":"a.csproj","environment":{"1FLAG":"x"}}""" },
        { "environment key with a hyphen", """{"name":"orders","project":"a.csproj","environment":{"MY-FLAG":"x"}}""" },
        { "environment value that is a number", """{"name":"orders","project":"a.csproj","environment":{"FLAG":1}}""" },
    };

    /// <summary>
    /// 正文禁止、JSON Schema 却表达不了的写法：两个成员之间的比较，连同缺省值的比较
    /// </summary>
    /// <remarks>
    /// <c>packaging/app-manifest.md</c>「Schema 之外的约束」列的就是这几条，<c>xihan pack</c> 读取清单时拒绝。哪一条将来能在 Schema 里表达了，把它挪到 <see cref="RejectedApps"/>。清单指向的文件与目录是否存在同样不在 Schema 里，无从举例
    /// </remarks>
    public static TheoryData<string, string> CrossFieldApps { get; } = new()
    {
        { "grpc port equal to the http port", """{"name":"orders","project":"a.csproj","ports":{"http":8080,"grpc":8080}}""" },
        { "grpc port equal to the default http port", """{"name":"orders","project":"a.csproj","ports":{"grpc":8080}}""" },
        { "startup shorter than the period", """{"name":"orders","project":"a.csproj","probes":{"startupSeconds":5,"periodSeconds":10}}""" },
        { "period longer than the default startup", """{"name":"orders","project":"a.csproj","probes":{"periodSeconds":120}}""" },
        { "scaling max below min", """{"name":"orders","project":"a.csproj","scaling":{"min":3,"max":2}}""" },
    };

    [Theory]
    [MemberData(nameof(AcceptedApps))]
    public void AppSchema_AcceptsWhatTheBodyAllows(string name, string manifest)
        => Assert.True(ValidateApp(manifest) is not { } violation, $"App manifest '{name}' is allowed by packaging/app-manifest.md, so the schema must accept it.");

    [Theory]
    [MemberData(nameof(RejectedApps))]
    public void AppSchema_RejectsWhatTheBodyForbids(string name, string manifest)
        => Assert.True(ValidateApp(manifest) is not null, $"App manifest '{name}' is forbidden by packaging/app-manifest.md, so the schema must reject it.");

    [Theory]
    [MemberData(nameof(CrossFieldApps))]
    public void AppSchema_LeavesCrossFieldRulesToTheReader(string name, string manifest)
        => Assert.True(ValidateApp(manifest) is null, $"App manifest '{name}' breaks a rule the schema could not express; if it can now, move the example to the rejected ones.");

    [Fact]
    public void ManifestSchema_AgreesWithTheVectors()
    {
        var schema = SpecJsonSchema.Load(ManifestSchema);
        using var vectors = JsonDocument.Parse(File.ReadAllText(SpecVectors.PathOf("manifest", "manifests.json")));
        var failures = new List<string>();

        var accepted = 0;
        foreach (var (name, manifest, _) in Cases(vectors, "valid"))
        {
            accepted++;
            if (schema.Validate(manifest) is { } violation)
            {
                failures.Add($"Valid manifest '{name}' must satisfy the schema: {violation}");
            }
        }

        // RFC-0002 解析规则 2：第 3 步按 Schema 核对形状（kernel.manifest.invalid），第 4 步的跨字段约束（primitives.manifest.*）在形状合格之后才查，所以那些清单必须过得了 Schema
        var rejected = 0;
        var crossField = 0;
        foreach (var (name, manifest, key) in Cases(vectors, "invalid"))
        {
            var violation = schema.Validate(manifest);
            if (string.Equals(key, "kernel.manifest.invalid", StringComparison.Ordinal))
            {
                rejected++;
                if (violation is null)
                {
                    failures.Add($"Manifest '{name}' is rejected with '{key}', so the schema must reject it too.");
                }
            }
            else if (key!.StartsWith("primitives.manifest.", StringComparison.Ordinal))
            {
                crossField++;
                if (violation is not null)
                {
                    failures.Add($"Manifest '{name}' is rejected by the cross-field step with '{key}', so it must satisfy the schema: {violation}");
                }
            }
        }

        // 向量换了写法时一条都没核对到也会通过，所以三类都要有
        Assert.True(accepted > 0 && rejected > 0 && crossField > 0, $"Checked {accepted} valid, {rejected} shape-invalid and {crossField} cross-field manifests; each must be non-zero.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData("""{"$schema":"https://json-schema.org/draft/2020-12/schema","minProperties":1}""", "'#/minProperties' is not a keyword")]
    [InlineData("""{"$schema":"https://json-schema.org/draft/2020-12/schema","properties":{"a":{"$ref":"#/$defs/b"}}}""", "'#/properties/a/$ref' must point to")]
    [InlineData("""{"$schema":"https://json-schema.org/draft/2020-12/schema","type":"number"}""", "'#/type' must be one of")]
    [InlineData("""{"$schema":"http://json-schema.org/draft-07/schema#"}""", "must declare '$schema'")]
    public void SchemaChecker_RefusesWhatItDoesNotUnderstand(string schema, string expected)
        => Assert.Contains(expected, Assert.Throws<InvalidOperationException>(() => new SpecJsonSchema(schema)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("""{"uniqueItems":true}""", """[{"a":1,"b":2},{"b":2,"a":1}]""", false)]
    [InlineData("""{"uniqueItems":true}""", """[1,2]""", true)]
    [InlineData("""{"minItems":1}""", "[]", false)]
    [InlineData("""{"items":{"type":"integer"}}""", "[1,1.0]", true)]
    [InlineData("""{"items":{"type":"integer"}}""", "[1,1.5]", false)]
    [InlineData("""{"maxLength":1}""", "\"\\ud83d\\ude00\"", true)]
    [InlineData("""{"pattern":"^[$]a\\$$"}""", "\"$a$\"", true)]
    [InlineData("""{"pattern":"^a$"}""", "\"a\\n\"", false)]
    [InlineData("""{"$ref":"#/$defs/a","maxLength":2,"$defs":{"a":{"minLength":2}}}""", "\"abc\"", false)]
    [InlineData("""{"$ref":"#/$defs/a","maxLength":2,"$defs":{"a":{"minLength":2}}}""", "\"a\"", false)]
    [InlineData("""{"propertyNames":{"pattern":"^a"},"additionalProperties":{"type":"string"}}""", """{"b":"x"}""", false)]
    public void SchemaChecker_FollowsTheKeywords(string members, string instance, bool valid)
    {
        var schema = new SpecJsonSchema("""{"$schema":"https://json-schema.org/draft/2020-12/schema",""" + members[1..]);
        using var document = JsonDocument.Parse(instance);

        Assert.Equal(valid, schema.Validate(document.RootElement) is null);
    }

    /// <summary>
    /// 按应用清单 Schema 校验一份清单
    /// </summary>
    /// <param name="manifest">清单的 JSON 文本</param>
    /// <returns>第一处违规；合格为 <see langword="null"/></returns>
    private static string? ValidateApp(string manifest)
    {
        using var document = JsonDocument.Parse(manifest);
        return SpecJsonSchema.Load(AppSchema).Validate(document.RootElement);
    }

    /// <summary>
    /// 清单向量里一组用例的名字、清单与期望的消息键
    /// </summary>
    /// <remarks>
    /// 以 <c>text</c> 给出原文的用例是 JSON 值表达不了的写法，在 Schema 之前就被拒绝，不在此列
    /// </remarks>
    /// <param name="vectors">向量文件</param>
    /// <param name="group"><c>valid</c> 或 <c>invalid</c></param>
    /// <returns>各用例；<c>valid</c> 的消息键为 <see langword="null"/></returns>
    private static IEnumerable<(string Name, JsonElement Manifest, string? Key)> Cases(JsonDocument vectors, string group)
        => vectors.RootElement.GetProperty(group).EnumerateArray()
            .Where(static c => !c.TryGetProperty("text", out _))
            .Select(static c => (c.GetProperty("name").GetString()!, c.GetProperty("manifest"), c.TryGetProperty("error", out var error) ? error.GetProperty("messageKey").GetString() : null));
}
