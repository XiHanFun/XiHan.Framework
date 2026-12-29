// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel.Capabilities;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Kernel.Hosting;

/// <summary>
/// 传给 <see cref="IFeature.Configure"/> 的上下文：服务集合、配置、管道、已解析的绑定与权限注册表
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public sealed class FeatureContext
{
    /// <summary>
    /// 全部特性共用的启动核对列表，按登记顺序
    /// </summary>
    private readonly List<(string OwnerId, Action<IServiceProvider> Check)> _startupChecks;

    /// <summary>
    /// 创建特性上下文
    /// </summary>
    /// <remarks>
    /// 只由 <see cref="AppBuilder"/> 在配置阶段按拓扑顺序创建
    /// </remarks>
    /// <param name="node">本特性在已解析图中的节点</param>
    /// <param name="services">宿主的服务集合</param>
    /// <param name="configuration">宿主配置</param>
    /// <param name="pipeline">应用的管道构建器</param>
    /// <param name="bindings">宿主解析出的全部绑定</param>
    /// <param name="serviceBindingRoot">应用指定的 Service Binding 根目录；没有指定时为 <see langword="null"/></param>
    /// <param name="permissions">权限注册表</param>
    /// <param name="operations">应用级操作登记表</param>
    /// <param name="startupChecks">全部特性共用的启动核对列表，<see cref="AddStartupCheck"/> 往里追加</param>
    /// <param name="nodeRoles">本节点角色</param>
    internal FeatureContext(
        ResolvedNode node,
        IServiceCollection services,
        IConfiguration configuration,
        PipelineBuilder pipeline,
        IReadOnlyDictionary<string, BindingValue> bindings,
        string? serviceBindingRoot,
        PermissionRegistry permissions,
        OperationRegistry operations,
        List<(string OwnerId, Action<IServiceProvider> Check)> startupChecks,
        NodeRoles nodeRoles)
    {
        Node = node;
        Services = services;
        Configuration = configuration;
        Pipeline = pipeline;
        Bindings = bindings;
        ServiceBindingRoot = serviceBindingRoot;
        Permissions = permissions;
        Operations = operations;
        _startupChecks = startupChecks;
        NodeRoles = nodeRoles;
    }

    /// <summary>
    /// 本特性在已解析图中的节点
    /// </summary>
    public ResolvedNode Node { get; }

    /// <summary>
    /// 本节点角色
    /// </summary>
    /// <remarks>
    /// 构建应用时读一次，之后不变（RFC-0002「节点角色」，ADR-0370）。特性据此决定是否登记只在某些节点上运行的宿主服务（如 <c>BackgroundService</c>）：内核不管宿主服务的启停，只有 <see cref="IHostedFeature"/> 按清单的 <c>nodeRoles</c> 在本节点上休眠
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public NodeRoles NodeRoles { get; }

    /// <summary>
    /// 本特性的清单
    /// </summary>
    public Manifest Manifest => Node.Manifest;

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
    public PipelineBuilder Pipeline { get; }

    /// <summary>
    /// 宿主解析出的全部绑定
    /// </summary>
    /// <remarks>
    /// 装配时解析一次，此后不变；要在装配之后按同样的来源再解析见 <see cref="ServiceBindingRoot"/>
    /// </remarks>
    public IReadOnlyDictionary<string, BindingValue> Bindings { get; }

    /// <summary>
    /// 应用指定的 Service Binding 根目录
    /// </summary>
    /// <remarks>
    /// <see cref="AppBuilder.UseServiceBindingRoot"/> 给出的值；没有指定时为 <see langword="null"/>，这时根目录取环境变量 <c>SERVICE_BINDING_ROOT</c>。把它与 <see cref="Configuration"/> 交给 <see cref="BindingResolver.Resolve(IConfiguration, string?)"/>，就是内核解析 <see cref="Bindings"/> 的同一套来源：在装配之后还要解析绑定的特性（如插件宿主在配置每个插件时）用它，自定义的根目录才不会被环境变量顶掉（ADR-0268）
    /// </remarks>
    public string? ServiceBindingRoot { get; }

    /// <summary>
    /// 权限注册表
    /// </summary>
    public PermissionRegistry Permissions { get; }

    /// <summary>
    /// 应用级操作登记表
    /// </summary>
    public OperationRegistry Operations { get; }

    /// <summary>
    /// 把中间件注册为单例并加入管道指定阶段，归属为本特性的清单 ID
    /// </summary>
    /// <remarks>
    /// <c>placement</c> 取 <c>Placement.End</c>
    /// </remarks>
    /// <typeparam name="TMiddleware">中间件类型</typeparam>
    /// <param name="stage">加入的阶段</param>
    /// <returns>自身，便于连写</returns>
    public FeatureContext AddMiddleware<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TMiddleware>(PipelineStage stage)
        where TMiddleware : class, IPipelineMiddleware
        => AddMiddleware<TMiddleware>(stage, Placement.End);

    /// <summary>
    /// 把中间件注册为单例并加入管道指定阶段，归属为本特性的清单 ID
    /// </summary>
    /// <typeparam name="TMiddleware">中间件类型</typeparam>
    /// <param name="stage">加入的阶段</param>
    /// <param name="placement">在阶段内的位置</param>
    /// <returns>自身，便于连写</returns>
    public FeatureContext AddMiddleware<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TMiddleware>(PipelineStage stage, Placement placement)
        where TMiddleware : class, IPipelineMiddleware
    {
        // 应用或别的特性已登记同一中间件时沿用已有的登记，不覆盖
        Services.TryAddSingleton<TMiddleware>();
        Pipeline.UseAt<TMiddleware>(stage, placement, Manifest.Id);
        return this;
    }

    /// <summary>
    /// 登记一个操作
    /// </summary>
    /// <remarks>
    /// 实现按作用域注册到容器，描述以本特性为归属进入登记表；重复 ID 或超限抛出对应错误
    /// <c>schema</c> 取 <c>null</c>
    /// </remarks>
    /// <typeparam name="TOperation">操作实现</typeparam>
    /// <typeparam name="TRequest">请求类型</typeparam>
    /// <typeparam name="TResponse">响应类型</typeparam>
    /// <param name="contract">契约</param>
    /// <param name="requestInfo">请求类型的序列化元数据（源生成）</param>
    /// <param name="responseInfo">响应类型的序列化元数据（源生成）</param>
    /// <returns>自身，便于连写</returns>
    public FeatureContext AddOperation<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TOperation, TRequest, TResponse>(
        OperationContract contract,
        JsonTypeInfo<TRequest> requestInfo,
        JsonTypeInfo<TResponse> responseInfo)
        where TOperation : class, IOperation<TRequest, TResponse>
        => AddOperation<TOperation, TRequest, TResponse>(contract, requestInfo, responseInfo, null);

    /// <summary>
    /// 登记一个操作
    /// </summary>
    /// <remarks>
    /// 实现按作用域注册到容器，描述以本特性为归属进入登记表；重复 ID 或超限抛出对应错误
    /// </remarks>
    /// <typeparam name="TOperation">操作实现</typeparam>
    /// <typeparam name="TRequest">请求类型</typeparam>
    /// <typeparam name="TResponse">响应类型</typeparam>
    /// <param name="contract">契约</param>
    /// <param name="requestInfo">请求类型的序列化元数据（源生成）</param>
    /// <param name="responseInfo">响应类型的序列化元数据（源生成）</param>
    /// <param name="schema">请求与响应的 JSON Schema；由 <c>Kernel.Generators</c> 生成的登记代码提供，手写登记可省略</param>
    /// <returns>自身，便于连写</returns>
    public FeatureContext AddOperation<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TOperation, TRequest, TResponse>(
        OperationContract contract,
        JsonTypeInfo<TRequest> requestInfo,
        JsonTypeInfo<TResponse> responseInfo,
        OperationSchema? schema)
        where TOperation : class, IOperation<TRequest, TResponse>
    {
        ArgumentNullException.ThrowIfNull(contract);
        // 操作的实现每次调用一个作用域、一个实例，描述则进入全应用共用的登记表
        Services.TryAddScoped<TOperation>();
        Operations.Add(new OperationDescriptor<TOperation, TRequest, TResponse>(contract, Manifest.Id, requestInfo, responseInfo, schema)).ThrowIfFailure();
        return this;
    }

    /// <summary>
    /// 取清单声明的绑定
    /// </summary>
    /// <remarks>
    /// 必需的绑定在装配时已核对过有内容、类型与清单相同（ADR-0301），这里总取得到；取没给出的绑定抛出 <see cref="KernelErrors.MissingBinding"/>
    /// </remarks>
    /// <param name="name">清单 <c>bindings</c> 里声明的绑定名</param>
    /// <returns>绑定的值</returns>
    public BindingValue GetBinding(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Bindings.TryGetValue(name, out var binding)
            ? binding
            : throw new FrameworkException(KernelErrors.MissingBinding, $"Binding '{name}' required by feature '{Manifest.Id}' is not provided.");
    }

    /// <summary>
    /// 取可选绑定
    /// </summary>
    /// <param name="name">清单 <c>bindings</c> 里声明的绑定名</param>
    /// <returns>绑定的值；没有配置时无值</returns>
    public Maybe<BindingValue> FindBinding(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Bindings.TryGetValue(name, out var binding) ? Maybe.Some(binding) : default;
    }

    /// <summary>
    /// 登记本特性定义的权限
    /// </summary>
    /// <remarks>
    /// 归属为本特性的清单 ID；重复或超限抛出对应错误
    /// </remarks>
    /// <param name="permission">权限定义</param>
    /// <returns>自身，便于连写</returns>
    public FeatureContext AddPermission(PermissionDefinition permission)
    {
        Permissions.Add(Manifest.Id, permission).ThrowIfFailure();
        return this;
    }

    /// <summary>
    /// 登记一项启动核对
    /// </summary>
    /// <remarks>
    /// 给容器建好才能做的装配核对用（如授权能力核对操作契约按名引用的策略，ADR-0085）。宿主启动应用时，内核在容器建好之后、第一个特性启动之前按登记顺序各执行一次：任一抛出即终止启动，异常原样抛出（不包成 <see cref="KernelErrors.FeatureStartFailed"/>），之后的核对与全部特性都不再执行；重复启动时通过过的核对不再执行。启动核对不归 <see cref="KernelOptions.FailurePolicy"/> 管：它核对的是装配错误，隔离哪个特性都修不好。核对不通过时抛出携带错误码的 <see cref="FrameworkException"/>，一次列出全部问题
    /// </remarks>
    /// <param name="check">核对：参数是根服务提供器；通过时正常返回，不通过时抛出</param>
    /// <returns>自身，便于连写</returns>
    public FeatureContext AddStartupCheck(Action<IServiceProvider> check)
    {
        ArgumentNullException.ThrowIfNull(check);
        _startupChecks.Add((Manifest.Id, check));
        return this;
    }
}
