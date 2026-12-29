// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Observability.Abstractions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Observability.OpenTelemetry;

/// <summary>
/// OpenTelemetry 的能力包入口
/// </summary>
/// <remarks>
/// 提供 <c>observability.export@1</c>。内核的 Activity 与 Meter 加上 .NET 与 ASP.NET Core 内置的源与仪表按选项接到追踪、指标与日志提供者；配置了端点或标准环境变量时启用 OTLP 导出器，<c>Console</c> 为真时同时写到控制台。
/// 提供者在内核的启动核对里建出，早于任何特性启动（ADR-0353）
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class OpenTelemetryObservabilityFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.observability.opentelemetry",
        Package = "XiHan.Framework.Observability.OpenTelemetry",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Provider,
        Role = ManifestRole.Default,
        Provides = [new CapabilityDeclaration(ObservabilityCapabilities.Export, ObservabilityCapabilities.Version)],
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Contributes = new Contributions { Config = new ConfigContribution(OpenTelemetryOptions.ConfigurationSection) },
        Entry = typeof(OpenTelemetryObservabilityFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var options = OpenTelemetryOptions.FromConfiguration(context.Configuration);
        context.Services.AddSingleton(options);
        // 没被选中提供导出能力：只登记选项，不建 OpenTelemetry 管线
        if (!context.Node.IsSelectedFor(ObservabilityCapabilities.Export))
        {
            return;
        }

        // 三种信号共用一份资源描述：服务名、版本与机器名
        var builder = context.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(options.ServiceName, serviceVersion: options.ServiceVersion, serviceInstanceId: Environment.MachineName));
        // 追踪、指标、日志各自独立开关，关掉的信号不建提供者
        if (options.Tracing)
        {
            builder.WithTracing(tracing =>
            {
                tracing.AddSource([.. OpenTelemetryDefaults.Sources, .. options.Sources]);
                // 有上游决定的沿用上游，根 Span 按比例采样
                tracing.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(options.SamplingRatio)));
                if (options.Console)
                {
                    tracing.AddConsoleExporter();
                }
            });
        }

        if (options.Metrics)
        {
            builder.WithMetrics(metrics =>
            {
                metrics.AddMeter([.. OpenTelemetryDefaults.Meters, .. options.Meters]);
                // 开发用：同一份数据再写到控制台
                if (options.Console)
                {
                    metrics.AddConsoleExporter();
                }
            });
        }

        if (options.Logging)
        {
            builder.WithLogging(logging =>
            {
                // 开发用：同一份数据再写到控制台
                if (options.Console)
                {
                    logging.AddConsoleExporter();
                }
            });
        }

        if (options.ExportsOtlp)
        {
            // 跨信号的 OTLP 导出器：端点为空时按标准环境变量与默认端口决定
            var protocol = options.OtlpProtocol == OtlpProtocol.HttpProtobuf ? OtlpExportProtocol.HttpProtobuf : OtlpExportProtocol.Grpc;
            // 配置了端点：协议与端点都按配置
            if (options.OtlpEndpoint is { } endpoint)
            {
                builder.UseOtlpExporter(protocol, endpoint);
            }
            else
            {
                // 没配置端点：协议与端点都交给导出器按标准环境变量决定
                builder.UseOtlpExporter();
            }
        }

        // 提供者在启动核对里建出：核对在容器建好之后、任何特性启动之前执行，特性启动期间的 Span 与指标都收得到，与特性的先后无关。
        // OpenTelemetry 自带的宿主服务也建它们，但内核在宿主的 StartingAsync 里启动特性，那时它的 StartAsync 还没轮到（ADR-0353）
        context.AddStartupCheck(static services =>
        {
            _ = services.GetService<TracerProvider>();
            _ = services.GetService<MeterProvider>();
            _ = services.GetService<LoggerProvider>();
        });
    }
}
