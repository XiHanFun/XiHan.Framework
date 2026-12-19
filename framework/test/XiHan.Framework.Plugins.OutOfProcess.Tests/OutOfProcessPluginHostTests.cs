// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Plugins;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Localization.Abstractions;
using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Localization.InMemory;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Messaging.InMemory;
using XiHan.Framework.Plugins.OutOfProcess.Tests.Fixtures;
using XiHan.Framework.Plugins.Protocol;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Plugins.OutOfProcess.Tests;

/// <summary>
/// 进程外插件宿主的端到端用例
/// </summary>
/// <remarks>
/// 以真实的 EchoPlugin 子进程验证发现、握手、调用、本地化、回调、事件、崩溃重启、停止与运行期加载
/// </remarks>
public sealed class OutOfProcessPluginHostTests
{
    [Fact]
    public async Task Feature_DiscoversPlugin_RegistersProxyOperations_AndInvokesThroughThePipeline()
    {
        await using var host = await EchoPluginHost.StartAsync();
        var plugins = EchoPluginHost.PluginHost(host);

        var status = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
        Assert.Equal(LifecycleState.Ready, status.Status.State);
        Assert.Equal(1u, status.ProtocolVersion);
        Assert.NotNull(status.ProcessId);
        Assert.False(status.Lazy);

        var registry = host.Services.GetRequiredService<OperationRegistry>();
        var descriptor = registry.Find("echoes.create").ValueOrThrow();
        Assert.Equal(EchoPluginHost.PluginId, descriptor.OwnerId);
        Assert.True(descriptor.Contract.IsExposedTo(Expose.Http));
        Assert.False(descriptor.Contract.IsExposedTo(Expose.Grpc));
        Assert.NotNull(descriptor.Schema);
        Assert.Equal(Stability.Internal, registry.Find("echoes.crash").ValueOrThrow().Contract.Stability);

        var response = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"ping"}""", new Dictionary<string, string> { [BaggageKeys.Tenant] = "acme" });
        Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
        var payload = EchoPluginHost.Payload(response);
        Assert.Equal("ping", payload.GetProperty("text").GetString());
        Assert.Equal(EchoPluginHost.PluginId, payload.GetProperty("plugin").GetString());
        Assert.Equal("hello", payload.GetProperty("greeting").GetString());
        Assert.Equal("acme", payload.GetProperty("tenant").GetString());

        var health = host.App.Health();
        Assert.Equal(LifecycleState.Ready, health.State);
        var contribution = Assert.Single(health.Contributions, static c => c.Name == "plugins." + EchoPluginHost.PluginId);
        Assert.Equal(LifecycleState.Ready, contribution.State);
    }

    [Fact]
    public async Task PluginError_IsTranslatedWithTheHandshakeCatalog()
    {
        await using var host = await EchoPluginHost.StartAsync(static b => b.UseFeature<InMemoryLocalizationFeature>());

        var response = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":""}""");

        Assert.True(response.Outcome.IsFailure);
        Assert.Equal("ECHO_VALIDATION_001", response.Outcome.Error?.Code);
        Assert.Equal("echo.text.empty", response.Outcome.Error?.MessageKey);
        var localizer = host.Services.GetRequiredService<IMessageLocalizer>();
        Assert.Equal("文本不能为空。", localizer.Localize(response.Outcome.Error!, "zh-CN"));
        Assert.Equal("The text must not be empty.", localizer.Localize(response.Outcome.Error!, "en-US"));
    }

    [Fact]
    public async Task Callback_RunsWithPluginIdentity_AndRequiresTheGrantedPermission()
    {
        await using var granted = await EchoPluginHost.StartAsync(static b => b.UseFeature(PingFeature()));
        var relayed = await EchoPluginHost.InvokeAsync(granted, "echoes.relay", """{"operation":"pings.create","payload":{"name":"from-plugin"}}""");
        Assert.True(relayed.Outcome.IsSuccess, relayed.Outcome.ToString());
        var payload = EchoPluginHost.Payload(relayed);
        Assert.Equal("from-plugin", payload.GetProperty("name").GetString());
        Assert.Equal(EchoPluginHost.PluginId, payload.GetProperty("principal").GetString());
        Assert.Equal(OutOfProcessPluginHost.PluginScheme, payload.GetProperty("scheme").GetString());

        var unknown = await EchoPluginHost.InvokeAsync(granted, "echoes.relay", """{"operation":"pings.missing","payload":{}}""");
        Assert.Equal(KernelErrors.UnknownOperation, unknown.Outcome.Error?.Code);

        // 清单声明了 capability:kernel.pipeline 却没有授予：发现阶段就被拒绝、不启动进程，插件以 Failed 上报（lifecycle.md §1）
        await using var denied = await EchoPluginHost.StartAsync(grantPipeline: false);
        var status = EchoPluginHost.PluginHost(denied).FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
        Assert.Equal(LifecycleState.Failed, status.Status.State);
        Assert.Equal(PluginErrors.PermissionDenied, status.Status.Error?.Code);
        Assert.Null(status.ProcessId);
        Assert.Equal(LifecycleState.Degraded, denied.App.State);
        Assert.Equal(LifecycleState.Failed, Assert.Single(denied.App.Health().Contributions, static c => c.Name == "plugins." + EchoPluginHost.PluginId).State);
        Assert.False(denied.Services.GetRequiredService<OperationRegistry>().Find("echoes.create").HasValue);
    }

    /// <summary>
    /// 清单点名的宿主配置节要运营方授予才交给插件
    /// </summary>
    /// <remarks>
    /// 安全审查 S-02（ADR-0177）：原先插件在清单里写哪个 <c>XiHan:*</c> 节就拿到哪个，零权限的插件也能拿到 JWT 密钥与连接串
    /// </remarks>
    [Fact]
    public async Task ConfigurationSection_NotGranted_RejectsThePluginAtDiscovery()
    {
        await using var denied = await TestHost.StartAsync(static b => b.UseFeature<OutOfProcessPluginsFeature>(), EchoPluginHost.Configuration(grantPipeline: true, grantConfiguration: false, directory: null));
        var status = EchoPluginHost.PluginHost(denied).FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
        Assert.Equal(LifecycleState.Failed, status.Status.State);
        Assert.Equal(PluginErrors.PermissionDenied, status.Status.Error?.Code);
        Assert.Contains("config:XiHan:Echo", status.Status.Error?.Message, StringComparison.Ordinal);
        Assert.Null(status.ProcessId);
    }

    /// <summary>
    /// 清单声明的绑定要运营方授予才交给插件，绑定从哪个来源解析出来都一样
    /// </summary>
    /// <remarks>
    /// ADR-0177、ADR-0268：下发给插件的绑定与内核同源解析之后，挂载目录里的绑定也在可下发之列，把关的仍只有 <c>binding:&lt;名&gt;</c> 的授予
    /// </remarks>
    [Fact]
    public async Task Binding_DeclaredButNotGranted_RejectsThePluginAtDiscovery()
    {
        var root = Directory.CreateTempSubdirectory("xihan-plugin-bindings-");
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "db"));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "db", "uri"), "postgres://mounted/app");
            using var bound = new PluginCopy(EchoPluginHost.Directory);
            bound.EditManifest(static manifest => manifest.Replace("\"entry\": \"EchoPlugin\"", "\"bindings\": [ { \"name\": \"db\", \"type\": \"connection:relational\" } ],\n  \"entry\": \"EchoPlugin\"", StringComparison.Ordinal));

            // 授予了权限与配置节，唯独没有 binding:db：目录里有这个绑定也不下发，插件在发现时被拒、不启动进程
            await using var denied = await EchoPluginHost.StartAsync(b => b.UseServiceBindingRoot(root.FullName), directory: bound.Directory);

            var status = EchoPluginHost.PluginHost(denied).FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
            Assert.Equal(LifecycleState.Failed, status.Status.State);
            Assert.Equal(PluginErrors.PermissionDenied, status.Status.Error?.Code);
            Assert.Contains("binding:db", status.Status.Error?.Message, StringComparison.Ordinal);
            Assert.Null(status.ProcessId);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 清单声明并获批的绑定连同属性到达插件进程
    /// </summary>
    /// <remarks>
    /// ADR-0285。属性超过上限时配置这一步失败。EchoPlugin 不回报收到的绑定，这里看的是载体这一段：带属性的 <c>Configure</c> 请求插件照常应答、进入可服务状态；属性不能下发时宿主不发 <c>Configure</c>，插件停在 Failed，状态里的错误只带绑定名。请求里各字段的取值由 <c>PluginConfigureRequestsTests</c> 与向量 <c>binding-properties.json</c> 核对
    /// </remarks>
    [Fact]
    public async Task Binding_WithProperties_ReachesThePluginProcess_AndBeyondTheLimitsFailsTheConfigureStep()
    {
        var root = Directory.CreateTempSubdirectory("xihan-plugin-bindings-");
        try
        {
            // 只挂属性文件、没有 uri：修之前这个绑定整个不下发
            Directory.CreateDirectory(Path.Combine(root.FullName, "db"));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "db", "host"), "db.internal");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "db", "password"), "mounted-pw-3c1e");
            using var bound = new PluginCopy(EchoPluginHost.Directory);
            bound.EditManifest(static manifest => manifest.Replace("\"entry\": \"EchoPlugin\"", "\"bindings\": [ { \"name\": \"db\", \"type\": \"connection:relational\" } ],\n  \"entry\": \"EchoPlugin\"", StringComparison.Ordinal));
            (string Key, string Value)[] grants = [("XiHan:Plugins:OutOfProcess:Grants:xihan.samples.echo:2", "binding:db"), ("XiHan:Plugins:OutOfProcess:RestartLimit", "0")];

            await using (var delivered = await EchoPluginHost.StartAsync(b => b.UseServiceBindingRoot(root.FullName), directory: bound.Directory, extra: grants))
            {
                var status = EchoPluginHost.PluginHost(delivered).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status;
                Assert.True(status.State is LifecycleState.Ready or LifecycleState.Degraded, $"The plugin must accept a Configure request carrying binding properties, but it is {status.State}: {status.Error}");
            }

            // 属性多于 64 个：不少发、不截断，宿主不发 Configure
            for (var index = 0; index < 64; index++)
            {
                await File.WriteAllTextAsync(Path.Combine(root.FullName, "db", $"p{index:D2}"), "mounted-pw-3c1e");
            }

            await using var rejected = await EchoPluginHost.StartAsync(b => b.UseServiceBindingRoot(root.FullName), directory: bound.Directory, extra: grants);

            var failed = EchoPluginHost.PluginHost(rejected).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status;
            Assert.Equal(LifecycleState.Failed, failed.State);
            Assert.Equal(PluginErrors.Unexpected, failed.Error?.Code);
            Assert.Equal("binding 'db' has more than 64 properties", failed.Error?.Details?["reason"]);
            Assert.DoesNotContain("mounted-pw-3c1e", failed.Error!.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>
    /// 清单声明的必需绑定解析不出、或来源声明了别的类型时，宿主不发 <c>Configure</c>
    /// </summary>
    /// <remarks>
    /// ADR-0292。以前照发：必需的绑定不在请求里、或带着来源的类型，插件自己决定怎么办。核对的规则由 <c>PluginConfigureRequestsTests</c> 与向量 <c>binding-properties.json</c> 核对，这里看的是进程外载体把它当成配置这一步失败
    /// </remarks>
    [Fact]
    public async Task Binding_RequiredButNotProvided_OrOfAnotherType_FailsTheConfigureStep()
    {
        var root = Directory.CreateTempSubdirectory("xihan-plugin-bindings-");
        try
        {
            using var bound = new PluginCopy(EchoPluginHost.Directory);
            bound.EditManifest(static manifest => manifest.Replace("\"entry\": \"EchoPlugin\"", "\"bindings\": [ { \"name\": \"db\", \"type\": \"connection:relational\" } ],\n  \"entry\": \"EchoPlugin\"", StringComparison.Ordinal));
            (string Key, string Value)[] grants = [("XiHan:Plugins:OutOfProcess:Grants:xihan.samples.echo:2", "binding:db"), ("XiHan:Plugins:OutOfProcess:RestartLimit", "0")];

            await using (var missing = await EchoPluginHost.StartAsync(b => b.UseServiceBindingRoot(root.FullName), directory: bound.Directory, extra: grants))
            {
                var status = EchoPluginHost.PluginHost(missing).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status;
                Assert.Equal(LifecycleState.Failed, status.State);
                Assert.Equal(PluginErrors.Unexpected, status.Error?.Code);
                Assert.Equal("binding 'db' is required but not provided", status.Error?.Details?["reason"]);
            }

            Directory.CreateDirectory(Path.Combine(root.FullName, "db"));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "db", "type"), "connection:document");
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "db", "uri"), "mongodb://mounted-db-7f3a");
            await using var mistyped = await EchoPluginHost.StartAsync(b => b.UseServiceBindingRoot(root.FullName), directory: bound.Directory, extra: grants);

            var failed = EchoPluginHost.PluginHost(mistyped).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status;
            Assert.Equal(LifecycleState.Failed, failed.State);
            Assert.Equal("binding 'db' is of type 'connection:document' but the manifest declares 'connection:relational'", failed.Error?.Details?["reason"]);
            Assert.DoesNotContain("mounted-db-7f3a", failed.Error!.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Feature_HandsTheAppsServiceBindingRootToTheHost()
    {
        // 应用指定了绑定根目录时，宿主解析下发给插件的绑定必须用同一个根，否则会退回环境变量、读到另一套绑定（ADR-0268）
        var root = Path.Combine(Path.GetTempPath(), "xihan-plugin-bindings-" + Guid.NewGuid().ToString("N"));
        await using var custom = await TestHost.StartAsync(b => b.UseServiceBindingRoot(root).UseFeature<OutOfProcessPluginsFeature>());
        Assert.Equal(root, EchoPluginHost.PluginHost(custom).ServiceBindingRoot);

        // 没有指定时是 null：与内核一样取环境变量 SERVICE_BINDING_ROOT
        await using var defaults = await TestHost.StartAsync(static b => b.UseFeature<OutOfProcessPluginsFeature>());
        Assert.Null(EchoPluginHost.PluginHost(defaults).ServiceBindingRoot);
    }

    [Fact]
    public async Task Discovery_KeepsRejectedPluginsAsFailed_ReportsHealth_AndLogsThem()
    {
        var unreadable = Directory.CreateTempSubdirectory("xihan-plugin-tests-");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(unreadable.FullName, "xihan.manifest.json"), "{ not a manifest");
            using var missingEntry = new PluginCopy(EchoPluginHost.Directory);
            missingEntry.EditManifest(static manifest => manifest.Replace("\"entry\": \"EchoPlugin\"", "\"entry\": \"Missing\"", StringComparison.Ordinal));
            using var logs = new LogCapture();
            await using var host = await TestHost.StartAsync(
                static b => b.UseFeature<OutOfProcessPluginsFeature>(),
                [
                    new("XiHan:Plugins:OutOfProcess:Directories:0", unreadable.FullName),
                    new("XiHan:Plugins:OutOfProcess:Directories:1", missingEntry.Directory),
                    new("XiHan:Plugins:OutOfProcess:Grants:xihan.samples.echo:0", "capability:kernel.pipeline"),
                    new("XiHan:Plugins:OutOfProcess:Grants:xihan.samples.echo:1", "config:XiHan:Echo"),
                ],
                services => services.AddSingleton<ILoggerFactory>(new LoggerFactory([logs])));
            var plugins = EchoPluginHost.PluginHost(host);

            // 入口文件不存在：以清单 ID 登记为 Failed，可描述，没有进程
            var rejected = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
            Assert.Equal(LifecycleState.Failed, rejected.Status.State);
            Assert.Equal(PluginErrors.NotFound, rejected.Status.Error?.Code);
            Assert.Null(rejected.ProcessId);
            Assert.Equal(EchoPluginHost.PluginId, Assert.Single(plugins.Plugins).Manifest.Id);

            // 两者都是健康条目，宿主因此 Degraded；清单读不出来的没有清单 ID，条目名取目录名
            Assert.Equal(LifecycleState.Degraded, host.App.State);
            var contributions = host.App.Health().Contributions;
            Assert.Equal(LifecycleState.Failed, Assert.Single(contributions, static c => c.Name == "plugins." + EchoPluginHost.PluginId).State);
            var unreadableEntry = Assert.Single(contributions, c => c.Name == "plugins." + unreadable.Name);
            Assert.Equal(LifecycleState.Failed, unreadableEntry.State);
            Assert.Equal(PluginErrors.InvalidSource, unreadableEntry.Error?.Code);

            // 配置阶段还没有宿主日志，附着时补记为错误
            var errors = logs.Entries.Where(static e => e.Level == LogLevel.Error).Select(static e => e.Message).ToList();
            Assert.Contains(errors, static m => m.Contains(EchoPluginHost.PluginId, StringComparison.Ordinal) && m.Contains(PluginErrors.NotFound, StringComparison.Ordinal));
            Assert.Contains(errors, m => m.Contains(unreadable.FullName, StringComparison.Ordinal) && m.Contains(PluginErrors.InvalidSource, StringComparison.Ordinal));

            // 被拒的插件可以卸载
            Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);
            Assert.Empty(plugins.Plugins);
        }
        finally
        {
            unreadable.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Discovery_RejectsAPluginWhoseManifestContributesMiddleware_AndTheHostStillStarts()
    {
        // 只有 Wasm 插件能贡献中间件（RFC-0017「范围」）：清单写了 contributes.pipeline 的进程外插件在发现时被拒，
        // 不再照常加载、把这个字段静默忽略
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        copy.EditManifest(static manifest => manifest.Replace("\"contributes\": {", "\"contributes\": {\n    \"pipeline\": [ { \"middleware\": \"echo-guard\", \"stage\": \"observe\" } ],", StringComparison.Ordinal));
        using var logs = new LogCapture();
        await using var host = await EchoPluginHost.StartAsync(directory: copy.Directory, services: services => services.AddSingleton<ILoggerFactory>(new LoggerFactory([logs])));
        var plugins = EchoPluginHost.PluginHost(host);

        // 宿主照常启动，插件按发现时被拒登记：Failed、可描述、没有进程，代理操作没有登记
        var rejected = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
        Assert.Equal(LifecycleState.Failed, rejected.Status.State);
        Assert.Equal(PluginErrors.InvalidSource, rejected.Status.Error?.Code);
        Assert.Equal(PluginMessages.PipelineUnsupported, rejected.Status.Error?.MessageKey);
        Assert.Equal("echo-guard", rejected.Status.Error?.Details?["middleware"]);
        Assert.Null(rejected.ProcessId);
        Assert.False(host.Services.GetRequiredService<OperationRegistry>().Find("echoes.create").HasValue);

        // 是健康条目，宿主因此 Degraded 而不是启动失败；附着时记错误日志
        Assert.Equal(LifecycleState.Degraded, host.App.State);
        var entry = Assert.Single(host.App.Health().Contributions, static c => c.Name == "plugins." + EchoPluginHost.PluginId);
        Assert.Equal(LifecycleState.Failed, entry.State);
        Assert.Equal(PluginErrors.InvalidSource, entry.Error?.Code);
        Assert.Contains(logs.Entries, static e => e.Level == LogLevel.Error && e.Message.Contains(EchoPluginHost.PluginId, StringComparison.Ordinal) && e.Message.Contains(PluginErrors.InvalidSource, StringComparison.Ordinal));

        // 运行期显式加载同一个插件：同一错误直接返回给调用方，不登记
        Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);
        var loaded = await plugins.LoadAsync(new PluginSource(copy.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"])), CancellationToken.None);
        Assert.Equal(PluginErrors.InvalidSource, loaded.Error?.Code);
        Assert.Equal(PluginMessages.PipelineUnsupported, loaded.Error?.MessageKey);
        Assert.Empty(plugins.Plugins);
    }

    [Fact]
    public async Task DiscoveredPlugin_DeclaredPermissionCodes_AreRegisteredByTheHost()
    {
        // 副本清单在 contributes.permissions 里声明两个码：宿主在配置阶段登记代理操作时一并替它登记（ADR-0080）
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        copy.EditManifest(static manifest => manifest.Replace("\"operations\": [ \"echoes.create\"", "\"permissions\": [ \"echoes.audit\", \"echoes.export\" ], \"operations\": [ \"echoes.create\"", StringComparison.Ordinal));
        await using var host = await EchoPluginHost.StartAsync(directory: copy.Directory);
        Assert.Equal(LifecycleState.Ready, EchoPluginHost.PluginHost(host).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status.State);

        var permissions = host.Services.GetRequiredService<PermissionRegistry>();
        Assert.Equal("echoes.audit", permissions.Find("echoes.audit").ValueOrThrow().DisplayName);
        Assert.True(permissions.Find("echoes.export").HasValue);
        Assert.True(host.Services.GetRequiredService<OperationRegistry>().Find("echoes.create").HasValue);
    }

    [Fact]
    public async Task DiscoveredPlugin_DeclaringACodeTheHostDefines_FailsTheAssembly()
    {
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        copy.EditManifest(static manifest => manifest.Replace("\"operations\": [ \"echoes.create\"", "\"permissions\": [ \"echoes.audit\" ], \"operations\": [ \"echoes.create\"", StringComparison.Ordinal));

        try
        {
            // 宿主特性已定义 echoes.audit：插件再声明是冲突，配置阶段即启动失败
            var exception = await Assert.ThrowsAsync<FrameworkException>(() => EchoPluginHost.StartAsync(static b => b.UseFeature(new StubFeature(TestManifests.Create("xihan.app.audit"))
            {
                OnConfigure = static ctx => ctx.AddPermission(new PermissionDefinition("echoes.audit", "Audit echoes")),
            }), directory: copy.Directory));

            Assert.Equal(KernelErrors.DuplicatePermission, exception.Code);
            Assert.Contains("echoes.audit", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            // 启动失败没有宿主可释放，配置阶段已经启动的插件进程由用例自己结束，否则副本删不掉
            copy.KillProcesses();
        }
    }

    [Fact]
    public async Task Callback_IsDenied_WhenThePermissionIsGrantedButNotDeclared()
    {
        // 副本清单不声明任何权限，宿主却授予了 capability:kernel.pipeline：授予多于声明的部分不生效（invocation.md §5）
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        copy.EditManifest(static manifest => manifest.Replace("\"permissions\": [ \"capability:kernel.pipeline\" ]", "\"permissions\": [ ]", StringComparison.Ordinal));
        await using var host = await EchoPluginHost.StartAsync(static b => b.UseFeature(PingFeature()), directory: copy.Directory);
        Assert.Equal(LifecycleState.Ready, EchoPluginHost.PluginHost(host).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status.State);

        var relayed = await EchoPluginHost.InvokeAsync(host, "echoes.relay", """{"operation":"pings.create","payload":{"name":"from-plugin"}}""");

        // EchoPlugin 把回调被拒时尾部元数据里的错误码原样作为失败返回
        Assert.Equal(PluginErrors.CallbackDenied, relayed.Outcome.Error?.Code);
    }

    [Fact]
    public async Task HandlerException_IsReportedAsUnexpected_NotAsUnavailable()
    {
        await using var host = await EchoPluginHost.StartAsync();

        // operation 不是字符串：插件的处理器抛出，gRPC 以 Unknown 结束调用，进程仍在运行（invocation.md §3：除 Unavailable 外都是 PLUGINS_UNEXPECTED_001）
        var response = await EchoPluginHost.InvokeAsync(host, "echoes.relay", """{"operation":5}""");

        Assert.Equal(PluginErrors.Unexpected, response.Outcome.Error?.Code);
        Assert.StartsWith("Unknown:", response.Outcome.Error!.Details!["reason"] as string, StringComparison.Ordinal);
        Assert.Equal(LifecycleState.Ready, EchoPluginHost.PluginHost(host).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status.State);
    }

    [Fact]
    public async Task Deadline_IsPropagatedToThePlugin()
    {
        // 宿主这边的截止时间按注入的时钟判定（DeadlineMiddleware 与插件运行时都取容器里的 TimeProvider）：时钟不推进，宿主就不会
        // 自己超时，用例不受墙钟快慢影响。时钟从当前时刻起步，截止时间放在一小时后，gRPC 截止时间换算出的 grpc-timeout 也是一小时；
        // 带到 100 纳秒的零头，核对 RFC 3339 往返不丢精度
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await EchoPluginHost.StartAsync(static b => b.UseFeature(PingFeature()), services: s => s.AddSingleton<TimeProvider>(clock));
        var deadline = clock.GetUtcNow().AddHours(1).AddTicks(1_234_567);
        await using var scope = host.Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Deadline = deadline }, CancellationToken.None);

        // 插件把收到的 InvokeRequest.metadata 原样带进宿主回调 pings.create，宿主按其中的 deadline 建回调上下文（invocation.md §2）：
        // 回显出的截止时间就是插件进程收到的那一个
        var response = await scope.ServiceProvider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, new OperationRequest("echoes.relay", Encoding.UTF8.GetBytes("""{"operation":"pings.create","payload":{"name":"deadline"}}""")));

        Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
        var received = EchoPluginHost.Payload(response).GetProperty("deadline").GetDateTimeOffset();
        Assert.Equal(deadline.UtcTicks, received.UtcTicks);
    }

    [Theory]
    [InlineData(true, false, KernelErrors.DeadlineExceeded)]
    [InlineData(false, true, KernelErrors.Cancelled)]
    [InlineData(true, true, KernelErrors.DeadlineExceeded)]
    public async Task CancellationDuringAPluginCall_IsAttributedByTheDeadlineToken(bool deadlineReached, bool callerCancels, string expected)
    {
        // 插件调用进行中（echoes.relay 回调一直等待的宿主操作）时到截止时间、调用方取消或两者都发生：运行时把 gRPC 的 Cancelled
        // 原样写成取消、不按时钟判断，DeadlineMiddleware 按截止令牌归因——截止时间到了即超时，调用方同时取消也一样（RFC-0004）
        // 时钟从当前时刻起步、截止时间在一小时后：gRPC 按墙钟换算的截止时间不会先到，超时只来自宿主按注入时钟落下的定时取消
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var probe = new CancellationProbe();
        await using var host = await EchoPluginHost.StartAsync(b => b.UseFeature(new StubFeature(TestManifests.Create("xihan.app.waits"))
        {
            OnConfigure = ctx =>
            {
                ctx.Services.AddSingleton(probe);
                ctx.AddOperation<WaitOperation, PingRequest, PingResponse>(new OperationContract("waits.create"), PingJsonContext.Default.PingRequest, PingJsonContext.Default.PingResponse);
            },
        }), services: s => s.AddSingleton<TimeProvider>(clock));
        using var caller = new CancellationTokenSource();
        await using var scope = host.Services.CreateAsyncScope();
        var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { Deadline = clock.GetUtcNow().AddHours(1) }, caller.Token);
        var call = scope.ServiceProvider.GetRequiredService<IOperationInvoker>().InvokeAsync(context, new OperationRequest("echoes.relay", Encoding.UTF8.GetBytes("""{"operation":"waits.create","payload":{"name":"wait"}}"""))).AsTask();
        if (await Task.WhenAny(probe.Entered, call).WaitAsync(TimeSpan.FromSeconds(30)) != probe.Entered)
        {
            Assert.Fail($"The plugin call ended before its callback reached the host: {(await call).Outcome}.");
        }

        // 先到截止时间（定时取消在 Advance 里同步触发），再取消调用方的令牌
        if (deadlineReached)
        {
            clock.Advance(TimeSpan.FromHours(1));
        }

        if (callerCancels)
        {
            await caller.CancelAsync();
        }

        var response = await call.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(expected, response.Outcome.Error?.Code);
    }

    [Fact]
    public async Task Events_AreDeliveredToSubscribedPlugins()
    {
        await using var host = await EchoPluginHost.StartAsync(static b => b.UseFeature<InMemoryMessagingFeature>());
        await using var scope = host.Services.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IMessagePublisher>();

        var published = await publisher.PublishAsync("echo.events", new MessageEnvelope { Id = "evt-1", Source = "tests", Type = "echo.created", Data = "{}"u8.ToArray() }, CancellationToken.None);
        Assert.True(published.IsSuccess, published.ToString());

        Assert.True(await EchoPluginHost.WaitUntilAsync(() =>
        {
            var listed = EchoPluginHost.InvokeAsync(host, "events.list", "{}").GetAwaiter().GetResult();
            return listed.Outcome.IsSuccess && EchoPluginHost.Payload(listed).GetProperty("ids").EnumerateArray().Any(static id => id.GetString() == "evt-1");
        }, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Events_CarryTheDeliveryMode_SoEachSubscriptionOfATopicGetsItsOwn()
    {
        // 插件订阅 echo.events：不限类型的竞争订阅，加上只收 echo.cleared 的广播订阅
        await using var host = await EchoPluginHost.StartAsync(static b => b.UseFeature<InMemoryMessagingFeature>());
        await using var scope = host.Services.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IMessagePublisher>();

        var created = await publisher.PublishAsync("echo.events", new MessageEnvelope { Id = "evt-created", Source = "tests", Type = "echo.created", Data = "{}"u8.ToArray() }, CancellationToken.None);
        var cleared = await publisher.PublishAsync("echo.events", new MessageEnvelope { Id = "evt-cleared", Source = "tests", Type = "echo.cleared", Data = "{}"u8.ToArray() }, CancellationToken.None);
        Assert.True(created.IsSuccess, created.ToString());
        Assert.True(cleared.IsSuccess, cleared.ToString());

        // echo.cleared 以两种方式各到一次、各带自己的方式；echo.created 只有竞争订阅收
        string[] expected = ["competing:evt-created", "competing:evt-cleared", "broadcast:evt-cleared"];
        string[] deliveries = [];
        Assert.True(await EchoPluginHost.WaitUntilAsync(() =>
        {
            var listed = EchoPluginHost.InvokeAsync(host, "events.list", "{}").GetAwaiter().GetResult();
            deliveries = listed.Outcome.IsSuccess ? [.. EchoPluginHost.Payload(listed).GetProperty("deliveries").EnumerateArray().Select(static d => d.GetString()!)] : [];
            return expected.All(deliveries.Contains);
        }, TimeSpan.FromSeconds(10)), string.Join(", ", deliveries));
        Assert.Equal(expected.Order(StringComparer.Ordinal), deliveries.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task HandshakeFailureAtStartup_IsRetriedByTheRestartPolicy_AndTheOperationsAreRegisteredLate()
    {
        // 副本拿掉一个依赖：进程启动即崩溃、写不出握手行（发现阶段的握手失败）
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        var dependency = Path.Combine(copy.Directory, "Grpc.AspNetCore.Server.dll");
        File.Move(dependency, dependency + ".off");
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await EchoPluginHost.StartAsync(directory: copy.Directory, services: s => s.AddSingleton<TimeProvider>(clock));
        var plugins = EchoPluginHost.PluginHost(host);
        var registry = host.Services.GetRequiredService<OperationRegistry>();

        var failed = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
        Assert.Equal(LifecycleState.Failed, failed.Status.State);
        Assert.Equal(PluginErrors.Crashed, failed.Status.Error?.Code);
        Assert.Equal(0, failed.Restarts);
        Assert.Equal(LifecycleState.Degraded, host.App.State);
        Assert.False(registry.Find("echoes.create").HasValue);

        // 依赖放回后，把宿主时钟推过退避（1 秒起），第一次重试就成功：不是一次失败就永远放弃（handshake.md §5）
        File.Move(dependency + ".off", dependency);
        Assert.True(await RecoversAfterBackoffAsync(plugins, clock, TimeSpan.FromSeconds(60)));
        Assert.Equal(1, plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts);
        Assert.Equal(LifecycleState.Ready, host.App.State);

        // 声明到这时才有：代理操作按运行期加载补登记，经内核调用器可用
        Assert.True(registry.Find("echoes.create").HasValue);
        var response = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"late"}""");
        Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
    }

    [Fact]
    public async Task HandshakeFailureOfARuntimeLoad_IsReturned_AndThenRetried()
    {
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        var dependency = Path.Combine(copy.Directory, "Grpc.AspNetCore.Server.dll");
        File.Move(dependency, dependency + ".off");
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<OutOfProcessPluginsFeature>(), services: s => s.AddSingleton<TimeProvider>(clock));
        var plugins = host.Services.GetRequiredService<IPluginHost>();

        var loaded = await plugins.LoadAsync(new PluginSource(copy.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"])), CancellationToken.None);

        // 失败返回给调用方，插件保持 Failed 并按重启策略重试（lifecycle.md §6）
        Assert.Equal(PluginErrors.Crashed, loaded.Error?.Code);
        Assert.Equal(LifecycleState.Failed, Assert.Single(plugins.Plugins).State);
        File.Move(dependency + ".off", dependency);
        var diagnostics = EchoPluginHost.PluginHost(host);
        Assert.True(await RecoversAfterBackoffAsync(diagnostics, clock, TimeSpan.FromSeconds(60)));
        Assert.Equal(LifecycleState.Ready, Assert.Single(plugins.Plugins).State);

        // 退避只过了一次：依赖放回后的第一次重试就成功
        Assert.Equal(1, diagnostics.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts);
        var response = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"late"}""");
        Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
    }

    [Fact]
    public async Task Crash_MarksFailed_DegradesTheApp_AndRestartsWithBackoff()
    {
        await using var host = await EchoPluginHost.StartAsync();
        var plugins = EchoPluginHost.PluginHost(host);
        var firstProcess = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().ProcessId;

        var crashed = await EchoPluginHost.InvokeAsync(host, "echoes.crash", "{}");
        Assert.True(crashed.Outcome.IsFailure);

        Assert.True(await EchoPluginHost.WaitUntilAsync(() => plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status.State == LifecycleState.Failed, TimeSpan.FromSeconds(10)));
        var failed = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
        Assert.Equal(PluginErrors.Crashed, failed.Status.Error?.Code);
        Assert.Equal(LifecycleState.Degraded, host.App.State);
        Assert.True(host.App.Health().Ready);

        // 退避 1 秒后重启：新进程、累计重启次数 1、应用回到 Ready
        Assert.True(await EchoPluginHost.WaitUntilAsync(() => plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status.State == LifecycleState.Ready, TimeSpan.FromSeconds(20)));
        var restarted = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
        Assert.Equal(1, restarted.Restarts);
        Assert.NotEqual(firstProcess, restarted.ProcessId);
        Assert.Equal(LifecycleState.Ready, host.App.State);
        var response = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"again"}""");
        Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());
    }

    /// <summary>
    /// 重启次数用完之后插件停在 Failed，调用不再拉起进程，直到卸载再加载
    /// </summary>
    /// <remarks>
    /// <c>lifecycle.md</c> §6，ADR-0382。修之前次数用完只停掉后台重试，之后每次调用都按需再启动一次进程：配置还错着时调用拿到配置这一步的错误，改正之后调用就把插件带了起来
    /// </remarks>
    [Fact]
    public async Task RestartLimitReached_KeepsThePluginFailed_AndCallsAreUnavailable_UntilItIsReloaded()
    {
        var root = Directory.CreateTempSubdirectory("xihan-plugin-bindings-");
        try
        {
            // 清单声明必需的绑定 db，根目录里没有：每次配置都失败；时间窗内只许重启一次
            using var bound = new PluginCopy(EchoPluginHost.Directory);
            bound.EditManifest(static manifest => manifest.Replace("\"entry\": \"EchoPlugin\"", "\"bindings\": [ { \"name\": \"db\", \"type\": \"connection:relational\" } ],\n  \"entry\": \"EchoPlugin\"", StringComparison.Ordinal));
            (string Key, string Value)[] extra = [("XiHan:Plugins:OutOfProcess:Grants:xihan.samples.echo:2", "binding:db"), ("XiHan:Plugins:OutOfProcess:RestartLimit", "1")];
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
            using var logs = new LogCapture();
            await using var host = await EchoPluginHost.StartAsync(
                b => b.UseServiceBindingRoot(root.FullName),
                directory: bound.Directory,
                services: s => s.AddSingleton<TimeProvider>(clock).AddSingleton<ILoggerFactory>(new LoggerFactory([logs])),
                extra: extra);
            var plugins = EchoPluginHost.PluginHost(host);
            Assert.Equal(0, plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts);

            // 推过退避：唯一的一次重启同样配置失败，次数用完
            Assert.True(await RetriesAfterBackoffAsync(plugins, clock, TimeSpan.FromSeconds(30)), "The restart must start after the backoff.");
            Assert.True(await EchoPluginHost.WaitUntilAsync(() => logs.Entries.Any(static e => e.Message.Contains("reached the restart limit", StringComparison.Ordinal)), TimeSpan.FromSeconds(30)), "The failed restart must use up the restarts.");
            var exhausted = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
            Assert.Equal(LifecycleState.Failed, exhausted.Status.State);
            Assert.Equal("binding 'db' is required but not provided", exhausted.Status.Error?.Details?["reason"]);
            Assert.Equal(1, exhausted.Restarts);
            Assert.Null(exhausted.ProcessId);

            // 之后的调用不拉起进程，按插件不可用失败、带着 Failed 状态
            var refused = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"x"}""");
            Assert.Equal(PluginErrors.Unavailable, refused.Outcome.Error?.Code);
            Assert.Equal(PluginMessages.ProcessUnavailable, refused.Outcome.Error?.MessageKey);
            Assert.Equal("Failed", refused.Outcome.Error?.Details?["state"]);

            // 改正绑定也一样：调用不把插件带起来，仍没有进程、次数不变，应用保持 Degraded
            Directory.CreateDirectory(Path.Combine(root.FullName, "db"));
            await File.WriteAllTextAsync(Path.Combine(root.FullName, "db", "uri"), "postgres://mounted/app");
            Assert.Equal(PluginErrors.Unavailable, (await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"x"}""")).Outcome.Error?.Code);
            var still = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
            Assert.Equal(LifecycleState.Failed, still.Status.State);
            Assert.Null(still.ProcessId);
            Assert.Equal(1, still.Restarts);
            Assert.Equal(LifecycleState.Degraded, host.App.State);

            // 卸载再加载：新的运行时，重启计数从零起，插件照常服务
            Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);
            var reloaded = await plugins.LoadAsync(new PluginSource(bound.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo", "binding:db"])), CancellationToken.None);
            Assert.Equal(LifecycleState.Ready, reloaded.ValueOrThrow().State);
            Assert.Equal(0, plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts);
            var served = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"back"}""");
            Assert.True(served.Outcome.IsSuccess, served.Outcome.ToString());
            Assert.Equal(LifecycleState.Ready, host.App.State);

            // 计数确实重置：再崩溃一次，重新加载后的这一次重启照常进行
            Assert.True((await EchoPluginHost.InvokeAsync(host, "echoes.crash", "{}")).Outcome.IsFailure);
            Assert.True(await EchoPluginHost.WaitUntilAsync(() => plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status.State == LifecycleState.Failed, TimeSpan.FromSeconds(10)));
            Assert.True(await RecoversAfterBackoffAsync(plugins, clock, TimeSpan.FromSeconds(60)));
            Assert.Equal(1, plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts);
            Assert.True((await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"again"}""")).Outcome.IsSuccess);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task WorkDirectoryThatCannotBeCreated_FailsTheConfigureStep_AndIsRetriedWithBackoff()
    {
        // 工作目录的位置上是一个文件：目录建不出来。修之前异常穿出启动，整个宿主起不来；重启时穿出则后台重启就此结束
        var root = Directory.CreateTempSubdirectory("xihan-plugin-work-");
        var blocked = Path.Combine(root.FullName, EchoPluginHost.PluginId);
        await File.WriteAllTextAsync(blocked, "not a directory");
        try
        {
            var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
            using var logs = new LogCapture();
            await using var host = await EchoPluginHost.StartAsync(
                services: s => s.AddSingleton<TimeProvider>(clock).AddSingleton<ILoggerFactory>(new LoggerFactory([logs])),
                extra: ("XiHan:Plugins:OutOfProcess:WorkDirectory", root.FullName));
            var plugins = EchoPluginHost.PluginHost(host);

            // 宿主照常启动，只有这个插件停在 Failed：进程已丢弃，错误不带路径，完整异常进日志
            var failed = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow();
            Assert.Equal(LifecycleState.Failed, failed.Status.State);
            Assert.Equal((PluginErrors.Unexpected, PluginMessages.ProcessFailed), (failed.Status.Error?.Code, failed.Status.Error?.MessageKey));
            Assert.Equal("configure", failed.Status.Error?.Details?["phase"]);
            Assert.DoesNotContain(root.Name, failed.Status.Error!.ToString(), StringComparison.Ordinal);
            Assert.Null(failed.ProcessId);
            Assert.Contains(logs.Entries, static e => e.Level == LogLevel.Error && e.Exception is IOException && e.Message.Contains("work directory", StringComparison.Ordinal));

            // 第一次重启同样失败，后台不因此停下；挪开文件之后的下一次重启照常配置并启动
            Assert.True(await RetriesAfterBackoffAsync(plugins, clock, TimeSpan.FromSeconds(30)), "The restart must start after the backoff.");
            Assert.True(await EchoPluginHost.WaitUntilAsync(() => logs.Entries.Any(static e => e.Message.Contains("(attempt 2)", StringComparison.Ordinal)), TimeSpan.FromSeconds(30)), "The failed restart must schedule another one.");
            File.Delete(blocked);
            Assert.True(await RecoversAfterBackoffAsync(plugins, clock, TimeSpan.FromSeconds(60)));
            Assert.True(Directory.Exists(blocked));
            Assert.Equal(2, plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts);
            Assert.Equal(LifecycleState.Ready, host.App.State);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Stop_TerminatesThePluginProcess()
    {
        var host = await EchoPluginHost.StartAsync();
        var processId = EchoPluginHost.PluginHost(host).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().ProcessId!.Value;
        Assert.True(IsRunning(processId));

        await host.DisposeAsync();

        Assert.True(await EchoPluginHost.WaitUntilAsync(() => !IsRunning(processId), TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Stop_WithTheStopTimeoutUsedUp_StillTerminatesThePluginProcess()
    {
        // 内核给每个特性一个停止时限：前面的插件拖满时限之后，轮到后面的插件时令牌已经触发。修之前停止就此中断，进程与回调服务器都留着
        var feature = new OutOfProcessPluginsFeature();
        await using var host = await TestHost.StartAsync(b => b.UseFeature(feature), EchoPluginHost.Configuration());
        var processId = EchoPluginHost.PluginHost(host).FindStatus(EchoPluginHost.PluginId).ValueOrThrow().ProcessId!.Value;

        await feature.StopAsync(new CancellationToken(canceled: true)).WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.False(IsRunning(processId));
    }

    [Fact]
    public async Task Unload_CancelledAfterTheOperationsAreWithdrawn_StillTerminatesThePluginProcess()
    {
        // 撤回之后插件已不在名册里：这时放弃停止，进程就再没有人管了
        await using var host = await EchoPluginHost.StartAsync();
        var plugins = EchoPluginHost.PluginHost(host);
        var processId = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().ProcessId!.Value;
        using var cancellation = new CancellationTokenSource();
        using var withdrawn = host.Services.GetRequiredService<OperationRegistry>().GetChangeToken().RegisterChangeCallback(_ => cancellation.Cancel(), null);

        Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, cancellation.Token)).IsSuccess);

        Assert.True(cancellation.IsCancellationRequested);
        Assert.False(IsRunning(processId));
        Assert.Empty(plugins.Plugins);
    }

    [Fact]
    public async Task LoadAtRuntime_ReceivesEventsOnTopicsTheHostSubscribedForIt_AndWarnsAboutTheRest()
    {
        // ADR-0363：修之前运行期加载的插件只有配置阶段别的插件恰好订阅过的主题收得到，应用没法事先为它订阅，没订阅到的也不留痕迹
        using var logs = new LogCapture();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<OutOfProcessPluginsFeature>().UseFeature<InMemoryMessagingFeature>(),
            [new("XiHan:Plugins:OutOfProcess:HealthIntervalSeconds", "1")],
            services => services.AddSingleton<ILoggerFactory>(new LoggerFactory([logs])).AddOutOfProcessPluginSubscription("echo.events"));
        var plugins = host.Services.GetRequiredService<IPluginHost>();

        // 状态带上握手声明的订阅：echo.events 的竞争订阅与只收 echo.cleared 的广播订阅
        var loaded = await plugins.LoadAsync(new PluginSource(EchoPluginHost.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"])), CancellationToken.None);
        Assert.Equal(
            [new PluginEventSubscription("echo.events", null, "competing"), new PluginEventSubscription("echo.events", "echo.cleared", "broadcast")],
            loaded.ValueOrThrow().Subscriptions);
        Assert.Equal(loaded.ValueOrThrow().Subscriptions, Assert.Single(plugins.Plugins).Subscriptions);

        // 预先订阅的竞争方式照常投递
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var published = await scope.ServiceProvider.GetRequiredService<IMessagePublisher>().PublishAsync("echo.events", new MessageEnvelope { Id = "evt-late", Source = "tests", Type = "echo.created", Data = "{}"u8.ToArray() }, CancellationToken.None);
            Assert.True(published.IsSuccess, published.ToString());
        }

        Assert.True(await EchoPluginHost.WaitUntilAsync(() =>
        {
            var listed = EchoPluginHost.InvokeAsync(host, "events.list", "{}").GetAwaiter().GetResult();
            return listed.Outcome.IsSuccess && EchoPluginHost.Payload(listed).GetProperty("ids").EnumerateArray().Any(static id => id.GetString() == "evt-late");
        }, TimeSpan.FromSeconds(10)));

        // 广播方式宿主没订阅：收不到，加载时记一条警告
        var warning = Assert.Single(logs.Entries, static e => e.Level == LogLevel.Warning && e.Message.Contains("not subscribed by the host", StringComparison.Ordinal));
        Assert.Contains(EchoPluginHost.PluginId, warning.Message, StringComparison.Ordinal);
        Assert.Contains("1 of its subscriptions", warning.Message, StringComparison.Ordinal);
        Assert.Contains("echo.events (broadcast)", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAndUnload_AtRuntime_UseThePluginHostContract()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<OutOfProcessPluginsFeature>(), [new("XiHan:Plugins:OutOfProcess:HealthIntervalSeconds", "1")]);
        var plugins = host.Services.GetRequiredService<IPluginHost>();
        var source = new PluginSource(EchoPluginHost.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"]));

        var loaded = await plugins.LoadAsync(source, CancellationToken.None);
        Assert.Equal(LifecycleState.Ready, loaded.ValueOrThrow().State);
        Assert.Equal(PluginErrors.AlreadyLoaded, (await plugins.LoadAsync(source, CancellationToken.None)).Error?.Code);

        var response = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"late"}""");
        Assert.True(response.Outcome.IsSuccess, response.Outcome.ToString());

        Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);
        Assert.Empty(plugins.Plugins);
        Assert.Equal(PluginErrors.NotFound, (await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).Error?.Code);
        // 卸载撤回了代理操作：按 ID 调用即操作未登记，不进管道（ADR-0085）
        Assert.Equal(KernelErrors.UnknownOperation, (await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"gone"}""")).Outcome.Error?.Code);

        // 直接再加载，不用重启宿主
        Assert.Equal(LifecycleState.Ready, (await plugins.LoadAsync(source, CancellationToken.None)).ValueOrThrow().State);
        var again = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"again"}""");
        Assert.True(again.Outcome.IsSuccess, again.Outcome.ToString());
        Assert.Equal("again", EchoPluginHost.Payload(again).GetProperty("text").GetString());
    }

    [Fact]
    public async Task RuntimeLoad_RegistersTheHandshakeCatalog_AndUnloadWithdrawsIt()
    {
        await using var host = await TestHost.StartAsync(static b => b.UseFeature<InMemoryLocalizationFeature>().UseFeature<OutOfProcessPluginsFeature>());
        var plugins = host.Services.GetRequiredService<IPluginHost>();
        var localizer = host.Services.GetRequiredService<IMessageLocalizer>();
        var source = new PluginSource(EchoPluginHost.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"]));
        Assert.False(localizer.Find("echo.text.empty", "zh-CN").HasValue);

        // 运行期加载的插件同样有目录：它的失败按调用方语言翻译（ADR-0252）
        Assert.True((await plugins.LoadAsync(source, CancellationToken.None)).IsSuccess);
        var failed = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":""}""");
        Assert.Equal("echo.text.empty", failed.Outcome.Error?.MessageKey);
        Assert.Equal("文本不能为空。", localizer.Localize(failed.Outcome.Error!, "zh-CN"));

        // 卸载随之撤回：键解析不到，退回描述
        Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);
        Assert.False(localizer.Find("echo.text.empty", "zh-CN").HasValue);
        Assert.Equal("echo.text.empty", localizer.Localize("echo.text.empty", "zh-CN", null));

        // 再加载重新登记，不撞上上一次的目录
        Assert.True((await plugins.LoadAsync(source, CancellationToken.None)).IsSuccess);
        Assert.Equal("The text must not be empty.", localizer.Localize("echo.text.empty", "en-US", null));
    }

    [Fact]
    public async Task RuntimeLoad_WithAConflictingCatalog_IsRejected_AndLeavesNothingBehind()
    {
        // 宿主已有同名目录，同一键同一区域的模板与插件的不同
        var host = new MessageCatalog("echo", new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["en-US"] = new Dictionary<string, string> { ["echo.text.empty"] = "Text is required." },
        });
        await using var app = await TestHost.StartAsync(static b => b.UseFeature<InMemoryLocalizationFeature>().UseFeature<OutOfProcessPluginsFeature>(), services: s => s.AddMessageCatalog(host));
        var plugins = app.Services.GetRequiredService<IPluginHost>();

        var loaded = await plugins.LoadAsync(new PluginSource(EchoPluginHost.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"])), CancellationToken.None);

        // 整组被拒：目录、权限码与代理操作都不留下，插件不在宿主里，宿主的目录不变
        Assert.Equal(LocalizationErrors.DuplicateCatalog, loaded.Error?.Code);
        Assert.Contains("'echo.text.empty'", loaded.Error?.Message, StringComparison.Ordinal);
        Assert.Empty(plugins.Plugins);
        Assert.DoesNotContain(app.Services.GetRequiredService<OperationRegistry>().All(), static d => d.OwnerId == EchoPluginHost.PluginId);
        Assert.Equal([host], app.Services.GetRequiredService<MessageCatalogRegistry>().Catalogs.Where(static c => c.Name == "echo"));
        Assert.Equal("Text is required.", app.Services.GetRequiredService<IMessageLocalizer>().Localize("echo.text.empty", "en-US", null));
    }

    [Fact]
    public async Task DiscoveredPlugin_Catalog_LeavesWithTheUnload_AndComesBackWithTheReload()
    {
        await using var host = await EchoPluginHost.StartAsync(static b => b.UseFeature<InMemoryLocalizationFeature>());
        var plugins = EchoPluginHost.PluginHost(host);
        var localizer = host.Services.GetRequiredService<IMessageLocalizer>();
        Assert.Equal("文本不能为空。", localizer.Localize("echo.text.empty", "zh-CN", null));

        // 配置阶段发现的插件的目录同样以清单 ID 为归属：卸载即撤回
        Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);
        Assert.False(localizer.Find("echo.text.empty", "zh-CN").HasValue);

        // 再加载按这次握手的目录重新登记
        Assert.True((await plugins.LoadAsync(new PluginSource(EchoPluginHost.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"])), CancellationToken.None)).IsSuccess);
        Assert.Equal("文本不能为空。", localizer.Localize("echo.text.empty", "zh-CN", null));
    }

    [Fact]
    public async Task Unload_WithdrawsTheProxyOperationsAndDeclaredCodes_AndADiscoveredPluginLoadsAgain()
    {
        // 配置阶段发现的插件：副本清单声明一个权限码，宿主连同代理操作一起登记（ADR-0080）
        using var copy = new PluginCopy(EchoPluginHost.Directory);
        copy.EditManifest(static manifest => manifest.Replace("\"operations\": [ \"echoes.create\"", "\"permissions\": [ \"echoes.audit\" ], \"operations\": [ \"echoes.create\"", StringComparison.Ordinal));
        await using var host = await EchoPluginHost.StartAsync(directory: copy.Directory);
        var plugins = EchoPluginHost.PluginHost(host);
        var operations = host.Services.GetRequiredService<OperationRegistry>();
        var permissions = host.Services.GetRequiredService<PermissionRegistry>();
        Assert.Equal(5, operations.All().Count(static d => d.OwnerId == EchoPluginHost.PluginId));

        Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);

        // 按归属一次撤回：插件的代理操作与它声明的码都不在了，调用即操作未登记
        Assert.DoesNotContain(operations.All(), static d => d.OwnerId == EchoPluginHost.PluginId);
        Assert.False(permissions.Find("echoes.audit").HasValue);
        Assert.Equal(KernelErrors.UnknownOperation, (await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"gone"}""")).Outcome.Error?.Code);

        // 同一插件直接再加载：重新登记，不撞上自己上一次留下的操作与码（KERNEL_OPERATION_001 / KERNEL_SECURITY_001）
        var reloaded = await plugins.LoadAsync(new PluginSource(copy.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"])), CancellationToken.None);
        Assert.Equal(LifecycleState.Ready, reloaded.ValueOrThrow().State);
        Assert.Equal(5, operations.All().Count(static d => d.OwnerId == EchoPluginHost.PluginId));
        Assert.True(permissions.Find("echoes.audit").HasValue);
        var after = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"reloaded"}""");
        Assert.True(after.Outcome.IsSuccess, after.Outcome.ToString());
        Assert.Equal("reloaded", EchoPluginHost.Payload(after).GetProperty("text").GetString());
    }

    [Fact]
    public async Task Unload_WhileCallsAreInFlight_EveryCallEndsWithAKnownOutcome_AndLaterCallsFindNoOperation()
    {
        await using var host = await EchoPluginHost.StartAsync();
        var plugins = EchoPluginHost.PluginHost(host);
        var outcomes = new ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();

        // 八个调用方不停调用；插件里每次停 20 毫秒，卸载时总有调用正在插件里执行或排在进程前
        var callers = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var response = await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"busy","delayMs":20}""");
                outcomes.Enqueue(response.Outcome.IsSuccess ? "ok" : response.Outcome.Error!.Code);
            }
        })).ToList();
        Assert.True(await EchoPluginHost.WaitUntilAsync(() => outcomes.Contains("ok"), TimeSpan.FromSeconds(10)));

        Assert.True((await plugins.UnloadAsync(EchoPluginHost.PluginId, CancellationToken.None)).IsSuccess);
        var completedBeforeUnload = outcomes.Count;
        // 卸载完成之后发起的调用都找不到操作；等到确实有这样的结果再停下调用方
        Assert.True(await EchoPluginHost.WaitUntilAsync(() => outcomes.Skip(completedBeforeUnload).Count(static o => o == KernelErrors.UnknownOperation) >= 8, TimeSpan.FromSeconds(10)));
        await stop.CancelAsync();
        await Task.WhenAll(callers);

        // 每个调用都正常结束（没有异常）：卸载前完成、撤回前已查到操作而在进程停止后以不可用结束、或撤回后找不到操作
        Assert.All(outcomes, static o => Assert.Contains(o, new[] { "ok", PluginErrors.Unavailable, KernelErrors.UnknownOperation }));
        Assert.Equal(KernelErrors.UnknownOperation, (await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"after"}""")).Outcome.Error?.Code);
        Assert.DoesNotContain(host.Services.GetRequiredService<OperationRegistry>().All(), static d => d.OwnerId == EchoPluginHost.PluginId);

        // 卸载干净：同一插件直接再加载并服务
        Assert.True((await plugins.LoadAsync(new PluginSource(EchoPluginHost.Directory, new PluginPermissions(["capability:kernel.pipeline", "config:XiHan:Echo"])), CancellationToken.None)).IsSuccess);
        Assert.True((await EchoPluginHost.InvokeAsync(host, "echoes.create", """{"text":"back"}""")).Outcome.IsSuccess);
    }

    /// <summary>
    /// 登记宿主侧操作 pings.create 的桩特性
    /// </summary>
    private static StubFeature PingFeature() => new(TestManifests.Create("xihan.app.pings"))
    {
        OnConfigure = static ctx => ctx.AddOperation<PingOperation, PingRequest, PingResponse>(new OperationContract("pings.create"), PingJsonContext.Default.PingRequest, PingJsonContext.Default.PingResponse),
    };

    /// <summary>
    /// 把宿主时钟推过一次重启退避，再按真实时间等插件回到 Ready
    /// </summary>
    /// <remarks>
    /// 重启退避与读握手行的时限按同一个宿主时钟计时，而重试拉起插件进程耗的是真实时间：重试开始后还推进，时钟会在进程启动期间走完握手时限，这次重试被记成握手超时、多重启一次。返回插件是否在 <paramref name="timeout"/> 内回到 Ready
    /// </remarks>
    private static async Task<bool> RecoversAfterBackoffAsync(OutOfProcessPluginHost plugins, FakeTimeProvider clock, TimeSpan timeout)
    {
        var retried = await RetriesAfterBackoffAsync(plugins, clock, timeout);

        // 重试已经开始：时钟停住，握手时限不会被推过，按真实时间等这次重试的结果
        return retried && await EchoPluginHost.WaitUntilAsync(() => plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Status.State == LifecycleState.Ready, timeout);
    }

    /// <summary>
    /// 把宿主时钟按秒推进，直到退避结束、开始一次重启
    /// </summary>
    /// <remarks>
    /// 只推进到重试开始为止，理由见 <see cref="RecoversAfterBackoffAsync"/>。返回是否在 <paramref name="timeout"/> 内开始了重启
    /// </remarks>
    private static Task<bool> RetriesAfterBackoffAsync(OutOfProcessPluginHost plugins, FakeTimeProvider clock, TimeSpan timeout)
    {
        var restarts = plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts;

        // 重启计数在退避结束后、拉起进程前递增：计数没变就还在退避里，只在这时推进时钟
        return EchoPluginHost.WaitUntilAsync(() =>
        {
            if (plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts == restarts)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
            }

            return plugins.FindStatus(EchoPluginHost.PluginId).ValueOrThrow().Restarts != restarts;
        }, timeout);
    }

    /// <summary>
    /// 进程是否仍在运行
    /// </summary>
    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
