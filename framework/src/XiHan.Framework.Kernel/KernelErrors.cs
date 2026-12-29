// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel;

/// <summary>
/// 内核错误码
/// </summary>
/// <remarks>
/// 登记在 <c>spec/conventions/error-codes.md</c>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class KernelErrors
{
    /// <summary>
    /// 能力解析失败：缺失依赖
    /// </summary>
    public const string MissingCapability = "KERNEL_CAPABILITY_001";

    /// <summary>
    /// 能力解析失败：循环依赖
    /// </summary>
    public const string CircularCapability = "KERNEL_CAPABILITY_002";

    /// <summary>
    /// 能力解析失败：版本约束冲突
    /// </summary>
    public const string CapabilityVersionConflict = "KERNEL_CAPABILITY_003";

    /// <summary>
    /// 同一能力有多个候选且未指定
    /// </summary>
    public const string AmbiguousProvider = "KERNEL_CAPABILITY_004";

    /// <summary>
    /// 清单 ID 重复
    /// </summary>
    public const string DuplicateManifest = "KERNEL_CAPABILITY_005";

    /// <summary>
    /// 清单文件不合法
    /// </summary>
    public const string InvalidManifest = "KERNEL_CAPABILITY_006";

    /// <summary>
    /// 中间件顺序约束成环
    /// </summary>
    public const string PipelineCycle = "KERNEL_PIPELINE_001";

    /// <summary>
    /// 阶段名未知
    /// </summary>
    public const string UnknownStage = "KERNEL_PIPELINE_002";

    /// <summary>
    /// 中间件已注册或约束引用了未注册的中间件
    /// </summary>
    public const string PipelineRegistration = "KERNEL_PIPELINE_003";

    /// <summary>
    /// 清单声明的绑定与解析结果不合
    /// </summary>
    /// <remarks>
    /// 装配特性时按 <see cref="Hosting.BindingRules"/> 核对：必需的绑定没有内容（没给，或只给了类型）、来源声明的类型与清单不同（必需与可选都核对）即启动失败；消息带特性的清单 ID 与规则给出的固定文本（RFC-0016「资源绑定与配置节」第 8 条，ADR-0301）。<see cref="Hosting.FeatureContext.GetBinding"/> 取没给出的绑定同此
    /// </remarks>
    public const string MissingBinding = "KERNEL_HOSTING_001";

    /// <summary>
    /// 特性启动或停止失败
    /// </summary>
    /// <remarks>
    /// 停止时抛出异常用同一个码，由消息键区分（错误码表的 <c>KERNEL_HOSTING_002</c>）；停止超时另有 <see cref="FeatureStopTimeout"/>
    /// </remarks>
    public const string FeatureStartFailed = "KERNEL_HOSTING_002";

    /// <summary>
    /// 特性停止超时
    /// </summary>
    public const string FeatureStopTimeout = "KERNEL_HOSTING_003";

    /// <summary>
    /// 应用状态不允许该操作
    /// </summary>
    public const string InvalidAppState = "KERNEL_HOSTING_004";

    /// <summary>
    /// 绑定目录超过大小或条目数的上限
    /// </summary>
    /// <remarks>
    /// 一个文件超过 <see cref="Hosting.BindingResolver.MaxFileBytes"/>、一个绑定目录里读的文件合计超过 <see cref="Hosting.BindingResolver.MaxBindingBytes"/>（RFC-0016「资源绑定与配置节」第 9 条，ADR-0292），或一个绑定目录里读的文件多于 <see cref="Hosting.BindingResolver.MaxBindingFiles"/> 个、根目录下的绑定多于 <see cref="Hosting.BindingResolver.MaxBindings"/> 个（第 10 条，ADR-0301）；配置错误，装配时启动失败
    /// </remarks>
    public const string BindingTooLarge = "KERNEL_HOSTING_005";

    /// <summary>
    /// 节点角色配置不合法
    /// </summary>
    /// <remarks>
    /// <c>XiHan:Hosting:Roles</c> 写成了单个值而不是列表、列表项不是角色名或不合 <see cref="Primitives.Manifests.NodeRoleName"/> 的文法、同一角色写了两次（RFC-0002「节点角色」，ADR-0370）；配置错误，构建应用时启动失败
    /// </remarks>
    [ApiLevel(Stability.Preview, "5.0")]
    public const string InvalidNodeRoles = "KERNEL_HOSTING_006";

    /// <summary>
    /// 应用未就绪或正在停止，暂不接收调用
    /// </summary>
    /// <remarks>
    /// 协议适配器据此返回 503
    /// </remarks>
    public const string NotServing = "KERNEL_UNAVAILABLE_001";

    /// <summary>
    /// 操作被限流
    /// </summary>
    /// <remarks>
    /// 固定窗口的许可用尽且队列已满；Resilience 阶段拒绝，<c>retryAfter</c> 秒后重试
    /// </remarks>
    public const string RateLimited = "KERNEL_UNAVAILABLE_002";

    /// <summary>
    /// 操作已达并发上限且队列已满
    /// </summary>
    /// <remarks>
    /// Resilience 阶段拒绝
    /// </remarks>
    public const string ConcurrencyExceeded = "KERNEL_UNAVAILABLE_003";

    /// <summary>
    /// 操作的熔断器打开，暂不执行
    /// </summary>
    /// <remarks>
    /// Resilience 阶段拒绝，<c>retryAfter</c> 秒后重试
    /// </remarks>
    public const string CircuitOpen = "KERNEL_UNAVAILABLE_004";

    /// <summary>
    /// 调用超过截止时间
    /// </summary>
    public const string DeadlineExceeded = "KERNEL_TIMEOUT_001";

    /// <summary>
    /// 调用被取消
    /// </summary>
    public const string Cancelled = "KERNEL_CANCELLED_001";

    /// <summary>
    /// 调用期间发生未处理异常
    /// </summary>
    public const string Unexpected = "KERNEL_UNEXPECTED_001";

    /// <summary>
    /// 权限码重复
    /// </summary>
    public const string DuplicatePermission = "KERNEL_SECURITY_001";

    /// <summary>
    /// 权限注册表已满
    /// </summary>
    public const string PermissionRegistryFull = "KERNEL_SECURITY_002";

    /// <summary>
    /// 操作未登记
    /// </summary>
    public const string UnknownOperation = "KERNEL_NOTFOUND_001";

    /// <summary>
    /// 操作载荷不合法
    /// </summary>
    public const string InvalidOperationPayload = "KERNEL_VALIDATION_001";

    /// <summary>
    /// 类型化调用的请求或响应类型与登记不符
    /// </summary>
    public const string OperationTypeMismatch = "KERNEL_VALIDATION_002";

    /// <summary>
    /// 请求不满足操作契约的 JSON Schema
    /// </summary>
    /// <remarks>
    /// Validate 阶段拒绝，不进 Handle
    /// </remarks>
    public const string SchemaViolation = "KERNEL_VALIDATION_003";

    /// <summary>
    /// 请求对象的自校验（<c>IValidatableObject</c>）失败
    /// </summary>
    /// <remarks>
    /// Validate 阶段拒绝，不进 Handle
    /// </remarks>
    public const string RequestInvalid = "KERNEL_VALIDATION_004";

    /// <summary>
    /// 操作引用了未登记的权限码
    /// </summary>
    /// <remarks>
    /// 装配完成时以 <see cref="FrameworkException"/> 抛出，启动失败；装配之后登记的操作（插件握手之后）在登记时返回失败
    /// </remarks>
    public const string UnregisteredPermission = "KERNEL_VALIDATION_005";

    /// <summary>
    /// 要求授权而没有判定者
    /// </summary>
    /// <remarks>
    /// 操作契约声明了权限码或策略，管道的 Authorize 阶段却没有中间件；或端点挂了授权要求，却没有装配授权能力。装配完成或宿主建请求管道时以 <see cref="FrameworkException"/> 抛出、启动失败；装配之后登记的操作以同码的校验错误登记失败（ADR-0217）
    /// </remarks>
    public const string AuthorizationMissing = "KERNEL_VALIDATION_006";

    /// <summary>
    /// Provider 不认识查询用到的条件
    /// </summary>
    /// <remarks>
    /// 查询所需的修订号高于 Provider 编译时的修订号；Provider 不读不认识的条件、不给出放宽了的结果，升级 Provider 包即可（RFC-0001「Provider 契约的演进」，ADR-0228）
    /// </remarks>
    public const string QueryRevisionUnsupported = "KERNEL_VALIDATION_007";

    /// <summary>
    /// 操作 ID 重复登记
    /// </summary>
    public const string DuplicateOperation = "KERNEL_OPERATION_001";

    /// <summary>
    /// 操作登记表已满
    /// </summary>
    public const string OperationRegistryFull = "KERNEL_OPERATION_002";

    /// <summary>
    /// 健康探针失败（抛出或超时）
    /// </summary>
    /// <remarks>
    /// 条目 Degraded，应用仍在服务
    /// </remarks>
    public const string HealthProbeFailed = "KERNEL_UNAVAILABLE_005";
}
