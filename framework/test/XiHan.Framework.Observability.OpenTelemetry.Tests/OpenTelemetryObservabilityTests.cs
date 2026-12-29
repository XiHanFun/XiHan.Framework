// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using XiHan.Framework.Kernel.Diagnostics;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Primitives;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Observability.OpenTelemetry.Tests;

/// <summary>
/// OpenTelemetry 特性：内核的 Span 与指标被导出、资源属性、信号开关与选项解析
/// </summary>
public sealed class OpenTelemetryObservabilityTests
{
    [Fact]
    public async Task Feature_ExportsKernelSpansAndMetrics_WithServiceResource()
    {
        var activities = new List<Activity>();
        var metrics = new List<Metric>();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<OpenTelemetryObservabilityFeature>(),
            [new("XiHan:Observability:OpenTelemetry:ServiceName", "orders-test"), new("XiHan:Observability:OpenTelemetry:ServiceVersion", "1.2.3")],
            services =>
            {
                services.ConfigureOpenTelemetryTracerProvider((_, tracing) => tracing.AddInMemoryExporter(activities));
                services.ConfigureOpenTelemetryMeterProvider((_, meters) => meters.AddInMemoryExporter(metrics));
            });
        Assert.Equal(["observability.export"], host.App.Graph["xihan.observability.opentelemetry"].SelectedCapabilities);

        // 提供者是惰性单例：先解析让监听器挂上
        var tracer = host.Services.GetRequiredService<TracerProvider>();
        var meter = host.Services.GetRequiredService<MeterProvider>();
        var attributes = tracer.GetResource().Attributes.ToDictionary(static a => a.Key, static a => a.Value);
        Assert.Equal("orders-test", attributes["service.name"]);
        Assert.Equal("1.2.3", attributes["service.version"]);

        // 结果由处理器写入：没有写结果的调用在指标与 Span 上标为 unset
        var outcome = await host.InvokeAsync(static context =>
        {
            context.SetOutcome(Result.Success());
            return ValueTask.CompletedTask;
        });
        Assert.True(outcome.IsSuccess);
        tracer.ForceFlush();
        var span = Assert.Single(activities, static a => a.OperationName == "xihan.invoke");
        Assert.Equal(FrameworkDiagnostics.SourceName, span.Source.Name);
        Assert.Equal("success", span.GetTagItem("xihan.outcome"));

        meter.ForceFlush();
        Assert.Contains(metrics, static m => m.Name == "xihan.invocations" && m.MeterName == FrameworkDiagnostics.SourceName);
        Assert.Contains(metrics, static m => m.Name == "xihan.invocation.duration");
    }

    [Fact]
    public async Task SamplingRatio_AppliesToKernelRoots_WhileUpstreamDecisionsAreFollowed()
    {
        var activities = new List<Activity>();
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<OpenTelemetryObservabilityFeature>(),
            [new("XiHan:Observability:OpenTelemetry:SamplingRatio", "0")],
            services => services.ConfigureOpenTelemetryTracerProvider((_, tracing) => tracing.AddInMemoryExporter(activities)));
        var tracer = host.Services.GetRequiredService<TracerProvider>();

        // 没有上游的调用是链路的根：比例 0 不采样
        (await host.InvokeAsync(static _ => ValueTask.CompletedTask)).ThrowIfFailure();

        // 有上游的调用沿用上游决定：采样的导出、不采样的不导出，与比例无关
        var sampledTrace = ActivityTraceId.CreateRandom().ToHexString();
        var unsampledTrace = ActivityTraceId.CreateRandom().ToHexString();
        foreach (var (traceId, flags) in new[] { (sampledTrace, ActivityTraceFlags.Recorded), (unsampledTrace, ActivityTraceFlags.None) })
        {
            await using var scope = host.Services.CreateAsyncScope();
            var context = App.CreateContext(scope.ServiceProvider, new InvocationContextOptions { TraceId = traceId, SpanId = "00f067aa0ba902b7", TraceFlags = flags }, CancellationToken.None);
            (await host.App.InvokeAsync(context, static _ => ValueTask.CompletedTask)).ThrowIfFailure();
        }

        tracer.ForceFlush();
        var span = Assert.Single(activities, static a => a.OperationName == "xihan.invoke");
        Assert.Equal(sampledTrace, span.TraceId.ToHexString());
        Assert.Equal("00f067aa0ba902b7", span.ParentSpanId.ToHexString());
    }

    [Fact]
    public async Task DisabledSignals_RegisterNoProviders()
    {
        await using var host = await TestHost.StartAsync(
            static b => b.UseFeature<OpenTelemetryObservabilityFeature>(),
            [new("XiHan:Observability:OpenTelemetry:Tracing", "false"), new("XiHan:Observability:OpenTelemetry:Metrics", "false"), new("XiHan:Observability:OpenTelemetry:Logging", "false")]);
        Assert.Null(host.Services.GetService<TracerProvider>());
        Assert.Null(host.Services.GetService<MeterProvider>());
        Assert.Null(host.Services.GetService<LoggerProvider>());
    }

    [Fact]
    public async Task GenericHost_BuildsProvidersBeforeAnyFeatureStarts()
    {
        // 名字每次不同：监听者是进程级的，别的用例建出的提供者听不到这两个名字
        var source = $"XiHan.Tests.Probe.{Guid.NewGuid():N}";
        var meter = $"XiHan.Tests.Probe.{Guid.NewGuid():N}";
        var probe = new TelemetryProbeFeature(source, meter);
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration["XiHan:Kernel:Banner:Enabled"] = "false";
        builder.Configuration[$"{OpenTelemetryOptions.ConfigurationSection}:Sources"] = source;
        builder.Configuration[$"{OpenTelemetryOptions.ConfigurationSection}:Meters"] = meter;
        // 计量提供者有读取器才启用仪表：两个信号各挂一个内存导出器，与部署时有导出器的情形一致
        builder.Services.ConfigureOpenTelemetryTracerProvider((_, tracing) => tracing.AddInMemoryExporter(new List<Activity>()));
        builder.Services.ConfigureOpenTelemetryMeterProvider((_, metrics) => metrics.AddInMemoryExporter(new List<Metric>()));
        // 探测特性排在前面：提供者不靠特性的启动顺序建出
        builder.AddXiHan(b => b.UseFeature(probe).UseFeature<OpenTelemetryObservabilityFeature>());
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(probe.TracingListened);
        Assert.True(probe.MetricsListened);
    }

    [Fact]
    public async Task OtlpProtocol_WithoutEndpoint_FailsInsteadOfBeingIgnored()
    {
        // 没有端点时导出器只看标准环境变量，配置里的协议不会生效：装配时报出来
        var error = Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Protocol", "HttpProtobuf"))));
        Assert.Contains("Otlp:Endpoint", error.Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Enabled", "true"), ("Otlp:Protocol", "Grpc"))));
        await Assert.ThrowsAsync<ArgumentException>(static () => TestHost.StartAsync(
            static b => b.UseFeature<OpenTelemetryObservabilityFeature>(),
            [new("XiHan:Observability:OpenTelemetry:Otlp:Protocol", "HttpProtobuf")]));

        // 与端点一起配置时照常生效
        var options = OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Protocol", "HttpProtobuf"), ("Otlp:Endpoint", "http://collector:4318")));
        Assert.Equal(OtlpProtocol.HttpProtobuf, options.OtlpProtocol);
    }

    [Fact]
    public void Options_ParseAndValidate_AndOtlpIsAutoDetected()
    {
        var options = OpenTelemetryOptions.FromConfiguration(Configuration(
            ("ServiceName", "svc"),
            ("SamplingRatio", "0.25"),
            ("Otlp:Endpoint", "http://collector:4318"),
            ("Otlp:Protocol", "httpprotobuf"),
            ("Console", "true"),
            ("Sources", "A, B"),
            ("Meters", "M")));
        Assert.Equal(("svc", 0.25, OtlpProtocol.HttpProtobuf, true), (options.ServiceName, options.SamplingRatio, options.OtlpProtocol, options.Console));
        Assert.Equal(new Uri("http://collector:4318"), options.OtlpEndpoint);
        Assert.Equal(["A", "B"], options.Sources);
        Assert.Equal(["M"], options.Meters);
        Assert.True(options.ExportsOtlp);

        var defaults = OpenTelemetryOptions.FromConfiguration(Configuration());
        Assert.True(defaults.Tracing && defaults.Metrics && defaults.Logging);
        Assert.Equal(1, defaults.SamplingRatio);
        Assert.False(defaults.Console);
        Assert.Null(defaults.Otlp);
        Assert.False(defaults.ExportsOtlp || Environment.GetEnvironmentVariable(OpenTelemetryDefaults.OtlpEndpointVariable) is not null);
        Assert.True(OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Enabled", "true"))).ExportsOtlp);
        Assert.False(OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Enabled", "false"), ("Otlp:Endpoint", "http://c:4317"))).ExportsOtlp);

        Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("SamplingRatio", "2"))));
        Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Endpoint", "not a uri"))));
        Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Endpoint", "http://c:4317"), ("Otlp:Protocol", "udp"))));
        // 枚举不收数字写法；消息里是完整的配置键（ADR-0255）
        Assert.Contains("'XiHan:Observability:OpenTelemetry:Otlp:Protocol' must be ", Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Endpoint", "http://c:4317"), ("Otlp:Protocol", "1")))).Message, StringComparison.Ordinal);
        Assert.Contains("'XiHan:Observability:OpenTelemetry:Otlp:Enabled' must be ", Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("Otlp:Enabled", "on")))).Message, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(static () => OpenTelemetryOptions.FromConfiguration(Configuration(("Tracing", "maybe"))));
        Assert.Throws<ArgumentOutOfRangeException>(static () => new OpenTelemetryOptions { SamplingRatio = -0.1 });
        Assert.Throws<ArgumentException>(static () => new OpenTelemetryOptions { ServiceName = " " });
        Assert.Contains(FrameworkDiagnostics.SourceName, OpenTelemetryDefaults.Sources);
        Assert.Contains("System.Runtime", OpenTelemetryDefaults.Meters);
    }

    [Fact]
    public void ServiceName_WithALoneSurrogate_IsRejected_AndAPairIsKept()
    {
        // RFC-0023「导出」（ADR-0334）：服务名随每个信号编成 UTF-8 发给后端，宽松编码之后只差在孤立代理项上的两个服务是同一个；修之前只拒空白
        foreach (var name in new[] { "orders\uD800", "\uDC00orders", "orders\uDE00\uD83D" })
        {
            Assert.Throws<ArgumentException>(() => new OpenTelemetryOptions { ServiceName = name });
            Assert.Throws<ArgumentException>(() => OpenTelemetryOptions.FromConfiguration(Configuration(("ServiceName", name))));
        }

        Assert.Equal("orders-😀", OpenTelemetryOptions.FromConfiguration(Configuration(("ServiceName", "orders-😀"))).ServiceName);
    }

    /// <summary>
    /// 组装 <c>XiHan:Observability:OpenTelemetry</c> 节下的配置
    /// </summary>
    private static IConfiguration Configuration(params (string Key, string Value)[] settings)
        => new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(static s => $"{OpenTelemetryOptions.ConfigurationSection}:{s.Key}", static s => (string?)s.Value)).Build();
}
