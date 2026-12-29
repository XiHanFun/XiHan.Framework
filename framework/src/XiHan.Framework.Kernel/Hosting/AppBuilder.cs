// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Diagnostics;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Resilience;
using XiHan.Framework.Kernel.Validation;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 应用构建器
/// </summary>
/// <remarks>
/// 收集特性、求解能力图谱、按拓扑顺序配置特性、把 <see cref="App"/> 与宿主服务注册进容器。容器由宿主构建；内核只配置 <see cref="IServiceCollection"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class AppBuilder
{
    /// <summary>
    /// 通过 <see cref="UseFeature(IFeature)"/> 加入的特性，按加入顺序
    /// </summary>
    private readonly List<IFeature> _features = [];

    /// <summary>
    /// 通过 <see cref="UseProvider"/> 在代码里显式指定的提供者：能力 ID → 清单 ID
    /// </summary>
    private readonly Dictionary<string, string> _providerSelections = new(StringComparer.Ordinal);

    /// <summary>
    /// 通过 <see cref="UseOptions"/> 覆盖的内核选项
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 时从配置读取
    /// </remarks>
    private KernelOptions? _options;

    /// <summary>
    /// 通过 <see cref="UseNodeRoles"/> 覆盖的本节点角色
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 时从配置读取
    /// </remarks>
    private NodeRoles? _nodeRoles;

    /// <summary>
    /// 通过 <see cref="UseServiceBindingRoot"/> 覆盖的 Service Binding 根目录
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> 时读环境变量
    /// </remarks>
    private string? _serviceBindingRoot;

    /// <summary>
    /// 是否已调用过 <see cref="Build"/>
    /// </summary>
    /// <remarks>
    /// 构建后禁止再修改
    /// </remarks>
    private bool _built;

    /// <summary>
    /// 已经开始配置的特性，按装配顺序
    /// </summary>
    /// <remarks>
    /// 构建失败时据此释放；构建成功后归 <see cref="App"/> 释放
    /// </remarks>
    private readonly List<IFeature> _configured = [];

    /// <summary>
    /// 创建构建器
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="configuration">应用配置</param>
    public AppBuilder(IServiceCollection services, IConfiguration configuration)
    {
        Services = services ?? throw new ArgumentNullException(nameof(services));
        Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        Pipeline = new PipelineBuilder();
    }

    /// <summary>
    /// 宿主的服务集合
    /// </summary>
    public IServiceCollection Services { get; }

    /// <summary>
    /// 宿主配置
    /// </summary>
    public IConfiguration Configuration { get; }

    /// <summary>
    /// 应用的管道构建器
    /// </summary>
    /// <remarks>
    /// 特性与应用都向它贡献中间件
    /// </remarks>
    public PipelineBuilder Pipeline { get; }

    /// <summary>
    /// 加入一个特性
    /// </summary>
    /// <typeparam name="TFeature">特性类型，要有无参构造函数</typeparam>
    /// <returns>自身，便于连写</returns>
    public AppBuilder UseFeature<TFeature>()
        where TFeature : class, IFeature, new()
        => UseFeature(new TFeature());

    /// <summary>
    /// 加入一个已创建的特性实例
    /// </summary>
    /// <remarks>
    /// 实例交给内核：装配过的特性实现了 <see cref="IAsyncDisposable"/> 或 <see cref="IDisposable"/> 时由内核释放，见 <see cref="IFeature"/>
    /// </remarks>
    /// <param name="feature">特性实例</param>
    /// <returns>自身，便于连写</returns>
    public AppBuilder UseFeature(IFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        EnsureNotBuilt();
        _features.Add(feature);
        return this;
    }

    /// <summary>
    /// 显式指定某个能力由哪份清单提供
    /// </summary>
    /// <remarks>
    /// 优先于配置 <c>XiHan:Providers:&lt;能力ID&gt;</c>
    /// </remarks>
    /// <param name="capabilityId">能力 ID</param>
    /// <param name="manifestId">提供者的清单 ID</param>
    /// <returns>自身，便于连写</returns>
    public AppBuilder UseProvider(string capabilityId, string manifestId)
    {
        EnsureNotBuilt();
        _providerSelections[CapabilityId.Validate(capabilityId)] = ManifestId.Validate(manifestId);
        return this;
    }

    /// <summary>
    /// 覆盖从配置读取的内核选项
    /// </summary>
    /// <param name="options">内核选项，整个替换，不与配置合并</param>
    /// <returns>自身，便于连写</returns>
    public AppBuilder UseOptions(KernelOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        EnsureNotBuilt();
        _options = options;
        return this;
    }

    /// <summary>
    /// 覆盖从配置 <c>XiHan:Hosting:Roles</c> 读取的本节点角色
    /// </summary>
    /// <remarks>
    /// 角色在构建时确定，之后不变；特性、容器与 <see cref="App.NodeRoles"/> 拿到的都是这一个值（RFC-0002「节点角色」，ADR-0370）
    /// </remarks>
    /// <param name="roles">本节点承担的角色</param>
    /// <returns>自身，便于连写</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public AppBuilder UseNodeRoles(NodeRoles roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        EnsureNotBuilt();
        _nodeRoles = roles;
        return this;
    }

    /// <summary>
    /// 覆盖 Service Binding 根目录（默认读环境变量 <c>SERVICE_BINDING_ROOT</c>）
    /// </summary>
    /// <remarks>
    /// 特性经 <see cref="FeatureContext.ServiceBindingRoot"/> 拿到同一个值：装配之后还要解析绑定的特性（插件宿主）据此与内核用同一个根（ADR-0268）
    /// </remarks>
    /// <param name="directory">根目录；为 <see langword="null"/> 时仍读环境变量</param>
    /// <returns>自身，便于连写</returns>
    public AppBuilder UseServiceBindingRoot(string? directory)
    {
        EnsureNotBuilt();
        _serviceBindingRoot = directory;
        return this;
    }

    /// <summary>
    /// 应用级地向管道贡献中间件
    /// </summary>
    /// <remarks>
    /// 归属缺省为 <see cref="PipelineBuilder.AppOwner"/>；按类型登记的中间件在 <see cref="Build"/> 时以单例补登记进容器，应用已有的登记不覆盖（RFC-0004「登记入口」）
    /// </remarks>
    /// <param name="configure">对管道构建器的修改，立即执行</param>
    /// <returns>自身，便于连写</returns>
    public AppBuilder ConfigurePipeline(Action<PipelineBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        EnsureNotBuilt();
        configure(Pipeline);
        return this;
    }

    /// <summary>
    /// 求解能力图谱、配置特性并注册 <see cref="App"/>
    /// </summary>
    /// <remarks>
    /// 只能调用一次。失败时先按装配的相反顺序释放已经开始配置的特性，再原样抛出；释放又出错的，异常以清单 ID 为键附在抛出的异常的 <see cref="Exception.Data"/> 里
    /// </remarks>
    /// <returns>已解析图</returns>
    public ResolvedGraph Build()
    {
        // 标记已构建，之后的修改一律拒绝。重复构建在这里就抛出，不能走到下面的释放：那些特性已经归建好的应用管
        EnsureNotBuilt();
        _built = true;
        try
        {
            return Assemble();
        }
        catch (Exception exception)
        {
            // 没有应用可以释放它们：配置时占住的资源（如插件宿主启动的进程）在这里放掉。
            // 构建是同步的，只能阻塞等待；放到线程池上执行，避开调用方的同步上下文
            foreach (var (featureId, failure) in Task.Run(() => FeatureRelease.RunAsync(_configured)).GetAwaiter().GetResult())
            {
                // 此时还没有日志：附在原异常上，不盖掉真正的失败原因
                exception.Data[featureId] = failure;
            }

            throw;
        }
    }

    /// <summary>
    /// 求解能力图谱、配置特性并登记全部服务
    /// </summary>
    /// <returns>已解析图</returns>
    private ResolvedGraph Assemble()
    {
        // 第一步：确定内核选项与节点角色，代码给出的优先于配置
        var options = _options ?? KernelOptions.FromConfiguration(Configuration);
        // 节点角色写错在构建时就报出，不等到某个特性启动；之后装配的每个特性看到的是同一个值
        var nodeRoles = _nodeRoles ?? NodeRoles.FromConfiguration(Configuration);
        // 内核清单永远参与求解，它是所有 kernel.* 能力的唯一提供者，也是图谱的根
        var manifests = new List<Manifest> { KernelCapabilities.Manifest };
        var featuresById = new Dictionary<string, IFeature>(StringComparer.Ordinal);
        // 第二步：收集各特性的清单并逐份校验
        foreach (var feature in _features)
        {
            var manifest = feature.Manifest ?? throw new FrameworkException(ErrorCode.InvalidArgument, $"Feature '{feature.GetType().FullName}' has a null manifest.");
            manifest.Validate().ThrowIfFailure();
            // 同一份清单 ID 出现两次：多半是同一个特性加了两遍
            if (!featuresById.TryAdd(manifest.Id, feature))
            {
                throw new FrameworkException(KernelErrors.DuplicateManifest, $"Manifest ID '{manifest.Id}' is used by more than one feature.");
            }

            manifests.Add(manifest);
        }

        // 提供者指定的优先级：代码里的 UseProvider 覆盖配置节 XiHan:Providers，后写入者胜出
        var selections = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var section in Configuration.GetSection("XiHan:Providers").GetChildren())
        {
            // 只有子键、没有值的节不是有效的指定，忽略
            if (section.Value is not null)
            {
                selections[section.Key] = section.Value;
            }
        }

        foreach (var (capability, manifestId) in _providerSelections)
        {
            selections[capability] = manifestId;
        }

        // 第三步：求解能力图谱、读取资源绑定，并建好全部特性共用的登记表
        var graph = CapabilityResolver.Resolve(manifests, selections);
        var bindings = BindingResolver.Resolve(Configuration, _serviceBindingRoot);
        var permissions = new PermissionRegistry();
        var operations = new OperationRegistry(permissions);
        var startupChecks = new List<(string OwnerId, Action<IServiceProvider> Check)>();

        // 内置中间件归属于内核清单并放在各自阶段开头，特性贡献的同阶段中间件都排在它们之后；
        // Resilience 阶段先截止时间再限制（同 Placement、同归属按注册顺序）
        if (options.UseBuiltInMiddleware)
        {
            Services.TryAddSingleton<ObserveMiddleware>();
            Services.TryAddSingleton<DeadlineMiddleware>();
            Services.TryAddSingleton(ResilienceOptions.FromConfiguration(Configuration));
            Services.TryAddSingleton<ResilienceMiddleware>();
            Services.TryAddSingleton<ValidationMiddleware>();
            Pipeline.UseAt<ObserveMiddleware>(PipelineStage.Observe, Placement.Beginning, KernelCapabilities.Manifest.Id);
            Pipeline.UseAt<DeadlineMiddleware>(PipelineStage.Resilience, Placement.Beginning, KernelCapabilities.Manifest.Id);
            Pipeline.UseAt<ResilienceMiddleware>(PipelineStage.Resilience, Placement.Beginning, KernelCapabilities.Manifest.Id);
            Pipeline.UseAt<ValidationMiddleware>(PipelineStage.Validate, Placement.Beginning, KernelCapabilities.Manifest.Id);
        }

        // 第四步：按拓扑顺序装配特性，被依赖的先配置
        var runtimes = new List<FeatureRuntime>();
        foreach (var node in graph.Nodes)
        {
            // 图里没有对应特性的只有内核清单，它不需要装配
            if (!featuresById.TryGetValue(node.Manifest.Id, out var feature))
            {
                continue;
            }

            // 声明了能力却一个都没被选中的节点（被显式 Provider 顶替的 default 等）不装配、不启动；
            // 只有声明了与能力选择无关的服务（如命名存储实例的 Provider）的特性在这里登记那一部分，不校验绑定
            if (node.IsShadowed)
            {
                if (feature is IShadowAwareFeature shadowAware)
                {
                    shadowAware.ConfigureShadowed(new FeatureContext(node, Services, Configuration, Pipeline, bindings, _serviceBindingRoot, permissions, operations, startupChecks, nodeRoles));
                }

                continue;
            }

            // 清单声明的绑定在构建期就核对，让缺的或错的资源在启动前暴露；规则与插件宿主是同一处（RFC-0016「资源绑定与配置节」第 8 条，ADR-0301）：
            // 必需的没有内容（没给，或只给了类型）、来源声明了别的类型（可选的也核对，给出了特性就会拿它去连）即启动失败，按清单的顺序报第一处；
            // 可选的没有内容由特性自己通过 FindBinding 处理。说明文本只带绑定名与类型，主值与属性不进异常
            foreach (var binding in node.Manifest.Bindings)
            {
                if (BindingRules.FindViolation(binding, bindings.TryGetValue(binding.Name, out var value) ? value : null).TryGetValue(out var violation))
                {
                    throw new FrameworkException(KernelErrors.MissingBinding, $"Feature '{node.Manifest.Id}' is not configured: {violation}.");
                }
            }

            // 先记下再配置：配置到一半抛出的特性也可能已经占住资源，同样要释放
            _configured.Add(feature);
            // 角色不相交的特性照常装配：它提供的能力、服务、操作与权限码别的特性还要用，只是在本节点上不启动（RFC-0002「节点角色」）
            feature.Configure(new FeatureContext(node, Services, Configuration, Pipeline, bindings, _serviceBindingRoot, permissions, operations, startupChecks, nodeRoles));
            runtimes.Add(new FeatureRuntime(node, feature, dormant: !nodeRoles.Admits(node.Manifest)));
        }

        // 装配完成：全部特性的操作与权限码都已登记（登记顺序按拓扑，定义权限的特性可能排在引用它的特性之后），
        // 此刻核对操作引用的权限码——未登记是编程错误，启动即失败；之后登记的操作（插件握手之后）由登记表逐个核对
        operations.RequireRegisteredPermissions();

        // Authorize 阶段没有中间件：契约上的权限与策略不会被判定，操作等于敞开。要求授权的操作让启动失败，此后登记的也一样（ADR-0217）
        if (!Pipeline.Occupies(PipelineStage.Authorize))
        {
            operations.RequireNoAuthorization();
        }

        // 按类型登记的中间件（特性的 AddMiddleware 与应用的 ConfigurePipeline 一样）补登记为单例：应用自己的登记不覆盖，
        // 不会等到第一次调用才因为容器里没有它而失败
        Pipeline.RegisterServices(Services);

        // 宿主可能已经注册了时间源、日志与审计，这里只补缺省实现，不覆盖
        Services.TryAddSingleton(TimeProvider.System);
        Services.TryAddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        Services.TryAddSingleton<IAuditSink>(NullAuditSink.Instance);
        // 出站地址策略总是可取：放行项写错在这里就启动失败，应用也可以先登记自己的选项
        Services.TryAddSingleton(OutboundAddressOptions.FromConfiguration(Configuration));
        Services.TryAddSingleton<OutboundAddressPolicy>();
        // 各载体读不出调用方给的截止时间时到这里记限频的告警：限频的状态在这个单例上，随容器存亡（ADR-0279）
        Services.TryAddSingleton<UnreadableDeadlineLog>();
        Services.AddSingleton(permissions);
        Services.AddSingleton(operations);
        Services.TryAddSingleton<IOperationInvoker, OperationInvoker>();
        // 当前调用的上下文访问器按作用域注册；宿主与测试基座一次调用一个作用域
        Services.TryAddScoped<InvocationAccessor>();
        Services.TryAddScoped<IInvocationAccessor>(static sp => sp.GetRequiredService<InvocationAccessor>());
        Services.AddSingleton(options);
        Services.AddSingleton(graph);
        Services.AddSingleton(nodeRoles);
        Services.AddSingleton(new AppModel(graph, runtimes, Pipeline, options, bindings, startupChecks, nodeRoles));
        Services.AddSingleton<App>();
        // 启动 Banner：宿主包在这之前登记了带应用版本的选项，应用也可以先登记自己的；是否打印到宿主启动时才看
        Services.TryAddSingleton(StartupBannerOptions.FromConfiguration(Configuration));
        Services.AddHostedService<StartupBannerService>();
        Services.AddHostedService<AppHostedService>();
        return graph;
    }

    /// <summary>
    /// 构建后再修改或重复构建时抛出 <see cref="KernelErrors.InvalidAppState"/>
    /// </summary>
    private void EnsureNotBuilt()
    {
        // 构建完成后图谱与服务已定，再改不会生效，所以直接抛出
        if (_built)
        {
            throw new FrameworkException(KernelErrors.InvalidAppState, "The AppBuilder has already been built and can no longer be modified or built again.");
        }
    }
}
