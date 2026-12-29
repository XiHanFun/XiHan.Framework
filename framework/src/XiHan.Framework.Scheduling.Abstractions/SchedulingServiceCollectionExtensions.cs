// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using XiHan.Framework.Primitives;
using XiHan.Framework.Scheduling.Abstractions.Calendars;
using XiHan.Framework.Scheduling.Abstractions.Jobs;
using XiHan.Framework.Scheduling.Abstractions.Schedulers;
using XiHan.Framework.Scheduling.Abstractions.Schedules;

namespace XiHan.Framework.Scheduling.Abstractions;

/// <summary>
/// 作业、作业类型、日历与引擎的登记
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public static class SchedulingServiceCollectionExtensions
{
    /// <summary>
    /// 登记一个作业类型（作用域服务），键为类型全名
    /// </summary>
    /// <remarks>
    /// 运行时登记的作业引用它
    /// </remarks>
    /// <typeparam name="TJob">作业类型</typeparam>
    /// <param name="services">服务集合</param>
    /// <returns>服务集合，便于连续登记</returns>
    public static IServiceCollection AddJobType<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>(this IServiceCollection services)
        where TJob : class, IJob
        => services.AddJobType<TJob>(JobTypeRegistry.KeyOf(typeof(TJob)));

    /// <summary>
    /// 以指定键登记一个作业类型（作用域服务）
    /// </summary>
    /// <typeparam name="TJob">作业类型</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="key">类型的键，存储里用它代表作业类型</param>
    /// <returns>服务集合，便于连续登记</returns>
    public static IServiceCollection AddJobType<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>(this IServiceCollection services, string key)
        where TJob : class, IJob
    {
        ArgumentNullException.ThrowIfNull(services);
        // 应用已自行注册过这个类型就保留应用的注册
        services.TryAddScoped<TJob>();
        services.GetJobTypeRegistry().Add(key, typeof(TJob));
        return services;
    }

    /// <summary>
    /// 登记一个代码定义的作业（手动计划即没有触发器）
    /// </summary>
    /// <remarks>
    /// 作业是作用域服务
    /// </remarks>
    /// <typeparam name="TJob">作业类型</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="name">作业名</param>
    /// <param name="schedule">计划；手动计划表示没有触发器</param>
    /// <returns>服务集合，便于连续登记</returns>
    public static IServiceCollection AddJob<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>(this IServiceCollection services, JobName name, JobSchedule schedule)
        where TJob : class, IJob
        => services.AddJob<TJob>(new JobDefinition(name, schedule, typeof(TJob)));

    /// <summary>
    /// 登记一个代码定义的作业
    /// </summary>
    /// <remarks>
    /// 作业是作用域服务。同名重复登记是编程错误；说明与数据有孤立的代理项、触发器名重复同样在这里抛出 <see cref="ArgumentException"/>，触发器引用的日历没有登记的在调度器启动时以 <see cref="FrameworkException"/> 失败（ADR-0335）
    /// </remarks>
    /// <typeparam name="TJob">作业类型，须与定义里的类型相同</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="definition">作业定义</param>
    /// <returns>服务集合，便于连续登记</returns>
    /// <exception cref="ArgumentException">同名重复登记，或定义不合法</exception>
    public static IServiceCollection AddJob<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TJob>(this IServiceCollection services, JobDefinition definition)
        where TJob : class, IJob
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        // 泛型参数与定义里的类型不一致是编程错误：只会登记其中一个，运行时找不到另一个
        if (definition.JobType != typeof(TJob))
        {
            throw new ArgumentException($"The definition's job type '{definition.JobType}' must be {typeof(TJob)}.", nameof(definition));
        }

        // 先以默认键登记类型，再把定义放进代码作业登记表，调度器同步时写入存储
        services.AddJobType<TJob>();
        services.GetJobRegistry().Add(definition);
        return services;
    }

    /// <summary>
    /// 登记一个排除日历
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <param name="name">日历名，符合作业名文法</param>
    /// <param name="calendar">排除日历</param>
    /// <returns>服务集合，便于连续登记</returns>
    public static IServiceCollection AddJobCalendar(this IServiceCollection services, string name, IJobCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.GetJobCalendars().Add(name, calendar);
        return services;
    }

    /// <summary>
    /// 取（没有就创建）代码作业登记表
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <returns>代码作业登记表</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static JobRegistry GetJobRegistry(this IServiceCollection services)
        => services.GetOrAddInstance(static () => new JobRegistry());

    /// <summary>
    /// 取（没有就创建）作业类型登记表
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <returns>作业类型登记表</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static JobTypeRegistry GetJobTypeRegistry(this IServiceCollection services)
        => services.GetOrAddInstance(static () => new JobTypeRegistry());

    /// <summary>
    /// 取（没有就创建）日历登记表
    /// </summary>
    /// <param name="services">服务集合</param>
    /// <returns>日历登记表</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static JobCalendars GetJobCalendars(this IServiceCollection services)
        => services.GetOrAddInstance(static () => new JobCalendars());

    /// <summary>
    /// 装配引擎
    /// </summary>
    /// <remarks>
    /// Provider 在注册了 <c>IJobStore</c> 与 <c>ILeaderElection</c> 后调用；引擎同时作为 <see cref="IJobScheduler"/>
    /// </remarks>
    /// <param name="services">服务集合</param>
    /// <param name="options">调度选项</param>
    /// <returns>服务集合，便于连续登记</returns>
    [ApiLevel(Stability.Preview, "5.0")]
    public static IServiceCollection AddJobSchedulerEngine(this IServiceCollection services, SchedulerOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        services.TryAddSingleton(options);
        // 先把三张登记表建好：应用一个作业都没登记时，引擎也能解析到空表
        services.GetJobRegistry();
        services.GetJobTypeRegistry();
        services.GetJobCalendars();
        services.TryAddSingleton<JobDispatcher>();
        services.TryAddSingleton<JobSchedulerEngine>();
        services.TryAddSingleton<IJobScheduler>(static sp => sp.GetRequiredService<JobSchedulerEngine>());
        return services;
    }

    /// <summary>
    /// 登记表以实例注册，多次调用返回同一对象，特性与应用可以共同填充
    /// </summary>
    /// <typeparam name="T">登记表的类型</typeparam>
    /// <param name="services">服务集合</param>
    /// <param name="create">创建一张空登记表</param>
    /// <returns>登记表实例</returns>
    private static T GetOrAddInstance<T>(this IServiceCollection services, Func<T> create)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(services);
        // 已有实例就复用：特性与应用填的是同一张表
        foreach (var descriptor in services)
        {
            if (descriptor.ServiceType == typeof(T) && descriptor.ImplementationInstance is T existing)
            {
                return existing;
            }
        }

        var instance = create();
        services.AddSingleton(instance);
        return instance;
    }
}
