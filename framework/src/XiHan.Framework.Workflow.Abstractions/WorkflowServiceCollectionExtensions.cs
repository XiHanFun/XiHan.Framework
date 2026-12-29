// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Workflow.Abstractions.Activities;
using XiHan.Framework.Workflow.Abstractions.Assignees;
using XiHan.Framework.Workflow.Abstractions.Definitions;
using XiHan.Framework.Workflow.Abstractions.Engine;
using XiHan.Framework.Workflow.Abstractions.Expressions;
using XiHan.Framework.Workflow.Abstractions.ExternalTasks;
using XiHan.Framework.Workflow.Abstractions.Simulation;
using XiHan.Framework.Workflow.Abstractions.Tasks;

namespace XiHan.Framework.Workflow.Abstractions;

/// <summary>
/// 登记活动、指派规则 Provider、结果处理器
/// </summary>
/// <remarks>
/// 以及 Provider 特性装配引擎用的 <see cref="AddWorkflowEngine"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class WorkflowServiceCollectionExtensions
{
    /// <summary>
    /// 登记活动
    /// </summary>
    /// <remarks>
    /// 作用域服务加登记表；同一类型名登记两个不同的类是编程错误
    /// </remarks>
    /// <typeparam name="TActivity">活动的实现类</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="type">活动类型名</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddActivity<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TActivity>(this IServiceCollection services, ActivityType type)
        where TActivity : class, IActivity
        => services.AddActivity<TActivity>(type, ActivityOutgoing.AllMatched, null);

    /// <summary>
    /// 登记一个活动并给出出边选择方式与面向设计器的描述
    /// </summary>
    /// <typeparam name="TActivity">活动的实现类</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="type">活动类型名</param>
    /// <param name="outgoing">节点完成后如何选出边，缺省走全部成立的出边</param>
    /// <param name="descriptor">面向设计器的描述；为 <see langword="null"/> 时只带类型名</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddActivity<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TActivity>(this IServiceCollection services, ActivityType type, ActivityOutgoing outgoing = ActivityOutgoing.AllMatched, ActivityDescriptor? descriptor = null)
        where TActivity : class, IActivity
    {
        ArgumentNullException.ThrowIfNull(services);
        // 实现类按作用域解析；登记表把类型名对应到它，引擎执行节点时按名字查
        services.TryAddScoped<TActivity>();
        services.GetActivityRegistry().Add(new ActivityDefinition(type, typeof(TActivity), outgoing, descriptor));
        return services;
    }

    /// <summary>
    /// 登记指派规则 Provider（作用域，可枚举）
    /// </summary>
    /// <typeparam name="TProvider">指派规则 Provider 的实现类</typeparam>
    /// <param name="services">服务集合</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddAssigneeProvider<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TProvider>(this IServiceCollection services)
        where TProvider : class, IAssigneeProvider
    {
        ArgumentNullException.ThrowIfNull(services);
        // 同一个实现类重复登记只算一次
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IAssigneeProvider, TProvider>());
        return services;
    }

    /// <summary>
    /// 登记结果处理器（作用域，可枚举）
    /// </summary>
    /// <typeparam name="THandler">结果处理器的实现类</typeparam>
    /// <param name="services">服务集合</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddWorkflowOutcomeHandler<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] THandler>(this IServiceCollection services)
        where THandler : class, IWorkflowOutcomeHandler
    {
        ArgumentNullException.ThrowIfNull(services);
        // 同一个实现类重复登记只算一次
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IWorkflowOutcomeHandler, THandler>());
        return services;
    }

    /// <summary>
    /// 取（必要时创建）活动登记表
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <returns>活动登记表</returns>
    internal static ActivityRegistry GetActivityRegistry(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // 登记表以实例注册，多次调用返回同一对象，特性与应用可以共同填充
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(ActivityRegistry) && descriptor.ImplementationInstance is ActivityRegistry existing)
            {
                return existing;
            }
        }

        // 第一次用到：建一个登记进去，后面的调用都会找到它
        var registry = new ActivityRegistry();
        services.AddSingleton(registry);
        return registry;
    }

    /// <summary>
    /// 装配引擎
    /// </summary>
    /// <remarks>
    /// 选项、内置活动与指派规则、求值器、校验、执行范围、引擎、定义目录、任务服务与轮询器。Provider 特性在登记存储、锁与 <see cref="Storage.IWorkflowTransaction"/> 后调用；重复调用无害
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <param name="options">引擎选项</param>
    /// <returns>同一个服务集合</returns>
    public static IServiceCollection AddWorkflowEngine(this IServiceCollection services, WorkflowOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        // 应用或 Provider 先登记过的以先登记的为准，后面的 TryAdd 都是这样
        services.TryAddSingleton(options);
        // 内置活动：类型名、出边选择方式与设计器描述一起登记
        services.AddActivity<StartActivity>(new ActivityType(ActivityTypes.Start), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.Start);
        services.AddActivity<EndActivity>(new ActivityType(ActivityTypes.End), ActivityOutgoing.None, BuiltInActivityDescriptors.End);
        services.AddActivity<TerminateActivity>(new ActivityType(ActivityTypes.Terminate), ActivityOutgoing.None, BuiltInActivityDescriptors.Terminate);
        services.AddActivity<SetVariableActivity>(new ActivityType(ActivityTypes.SetVariable), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.SetVariable);
        services.AddActivity<DecisionActivity>(new ActivityType(ActivityTypes.Decision), ActivityOutgoing.Exclusive, BuiltInActivityDescriptors.Decision);
        services.AddActivity<ParallelActivity>(new ActivityType(ActivityTypes.Parallel), ActivityOutgoing.All, BuiltInActivityDescriptors.Parallel);
        services.AddActivity<JoinActivity>(new ActivityType(ActivityTypes.Join), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.Join);
        services.AddActivity<DelayActivity>(new ActivityType(ActivityTypes.Delay), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.Delay);
        services.AddActivity<UserTaskActivity>(new ActivityType(ActivityTypes.UserTask), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.UserTask);
        services.AddActivity<PublishEventActivity>(new ActivityType(ActivityTypes.PublishEvent), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.PublishEvent);
        services.AddActivity<WaitSignalActivity>(new ActivityType(ActivityTypes.WaitSignal), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.WaitSignal);
        services.AddActivity<SubWorkflowActivity>(new ActivityType(ActivityTypes.SubWorkflow), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.SubWorkflow);
        services.AddActivity<ForEachActivity>(new ActivityType(ActivityTypes.ForEach), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.ForEach);
        services.AddActivity<LogActivity>(new ActivityType(ActivityTypes.Log), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.Log);
        services.AddActivity<FaultActivity>(new ActivityType(ActivityTypes.Fault), ActivityOutgoing.None, BuiltInActivityDescriptors.Fault);
        services.AddActivity<EventGatewayActivity>(new ActivityType(ActivityTypes.EventGateway), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.EventGateway);
        services.AddActivity<CompensateActivity>(new ActivityType(ActivityTypes.Compensate), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.Compensate);
        services.AddActivity<HttpActivity>(new ActivityType(ActivityTypes.Http), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.Http);
        services.AddActivity<ExternalTaskActivity>(new ActivityType(ActivityTypes.ExternalTask), ActivityOutgoing.AllMatched, BuiltInActivityDescriptors.ExternalTask);
        // 用工厂点名构造：两个公开构造都有候选，交给容器按「能解析的参数最多」挑，应用登记了 HttpClient 服务就会绕过地址策略
        services.TryAddSingleton(static sp => new WorkflowHttpClient(sp.GetRequiredService<OutboundAddressPolicy>()));
        services.AddAssigneeProvider<UserAssigneeProvider>();
        services.AddAssigneeProvider<StarterAssigneeProvider>();
        services.AddAssigneeProvider<ExpressionAssigneeProvider>();
        services.TryAddSingleton<IWorkflowExpressionEvaluator, WorkflowExpressionEvaluator>();
        services.TryAddScoped<AssigneeResolver>();
        services.TryAddScoped<WorkflowDefinitionValidator>();
        // 执行范围按作用域：引擎、目录、任务服务与外部任务服务共用它决定事务的加入或自开，并把实例锁持有到作用域结束
        services.TryAddScoped<WorkflowScope>();
        // 引擎以具体类型登记、接口转发到同一个实例：任务服务、外部任务服务与轮询器经内部入口消费自己的书签（ADR-0171）
        services.TryAddScoped<WorkflowEngine>();
        services.TryAddScoped<IWorkflowEngine>(static sp => sp.GetRequiredService<WorkflowEngine>());
        services.TryAddScoped<IWorkflowDefinitionCatalog, WorkflowDefinitionCatalog>();
        services.TryAddScoped<IWorkflowTaskService, WorkflowTaskService>();
        services.TryAddScoped<IWorkflowExternalTaskService, WorkflowExternalTaskService>();
        services.TryAddScoped<IWorkflowSimulator, WorkflowSimulator>();
        services.TryAddSingleton<DueBookmarkPoller>();
        return services;
    }
}
