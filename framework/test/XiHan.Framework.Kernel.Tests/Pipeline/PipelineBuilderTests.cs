// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Pipeline;
using XiHan.Framework.Kernel.Tests.Fixtures;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Tests.Pipeline;

/// <summary>
/// <see cref="PipelineBuilder"/> 的行为
/// </summary>
/// <remarks>
/// 阶段内排序键、相对约束、环与跨阶段约束的报错、重复注册、委托构建顺序与打印格式
/// </remarks>
public sealed class PipelineBuilderTests
{
    [Fact]
    public async Task UseNamedInstance_AllowsSeveralInstancesOfOneType_AndRunsEachOfThem()
    {
        var log = new List<string>();
        var services = new ServiceCollection().BuildServiceProvider();
        var builder = new PipelineBuilder()
            .UseNamedInstance("first", new MiddlewareA(log), PipelineStage.Observe, Placement.End, owner: "xihan.plugins.a")
            .UseNamedInstance("second", new MiddlewareA(log), PipelineStage.Observe, Placement.End, owner: "xihan.plugins.b");

        Assert.Equal(["first", "second"], builder.Describe().Select(static d => d.Name));
        Assert.Contains("MiddlewareA[first]", builder.Dump(), StringComparison.Ordinal);
        Assert.Contains("MiddlewareA[second]", builder.Dump(), StringComparison.Ordinal);

        var pipeline = builder.Build(_ => ValueTask.CompletedTask);
        await pipeline(App.CreateContext(services, CancellationToken.None));
        Assert.Equal(["enter:A", "enter:A", "exit:A", "exit:A"], log);
    }

    [Fact]
    public void UseNamedInstance_RejectsDuplicateNames_AndTypeConstraintsOnNamedInstances()
    {
        var log = new List<string>();
        var builder = new PipelineBuilder()
            .UseNamedInstance("first", new MiddlewareA(log), PipelineStage.Observe)
            .UseNamedInstance("second", new MiddlewareA(log), PipelineStage.Observe)
            .UseAt<MiddlewareB>(PipelineStage.Observe);

        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => builder.UseNamedInstance("first", new MiddlewareA(log), PipelineStage.Observe)).Code);
        // 同类型有多个命名实例时，按类型的约束无法指向其中某一个
        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => builder.Before<MiddlewareA, MiddlewareB>()).Code);
        // 约束的目标在排序时才解析：指向有多个命名实例的类型同样是登记错误
        builder.After<MiddlewareB, MiddlewareA>();
        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => builder.Describe()).Code);
    }

    [Fact]
    public void NamedConstraints_OrderNamedInstancesAmongThemselvesAndAgainstTypes()
    {
        var log = new List<string>();
        // 基准次序：B（归属 xihan.a）、first、second（归属 xihan.plugins.p，按登记顺序）
        var builder = new PipelineBuilder()
            .UseNamedInstance("p:first", new MiddlewareA(log), PipelineStage.Observe, Placement.End, owner: "xihan.plugins.p")
            .UseNamedInstance("p:second", new MiddlewareA(log), PipelineStage.Observe, Placement.End, owner: "xihan.plugins.p")
            .UseAt<MiddlewareB>(PipelineStage.Observe, Placement.End, owner: "xihan.a")
            .After("p:first", "p:second")
            .Before("p:second", typeof(MiddlewareB).FullName!);

        var order = builder.Describe().Select(static d => d.Name ?? d.Middleware.Name).ToList();

        // second 先于 B 与 first，B 与 first 之间保持基准次序
        Assert.Equal(["p:second", "MiddlewareB", "p:first"], order);
    }

    [Fact]
    public void NamedConstraints_RejectUnknownAmbiguousAndCrossStageNames_AndDetectCycles()
    {
        var log = new List<string>();
        var builder = new PipelineBuilder()
            .UseNamedInstance("p:first", new MiddlewareA(log), PipelineStage.Observe)
            .UseNamedInstance("p:second", new MiddlewareA(log), PipelineStage.Observe)
            .UseAt<MiddlewareC>(PipelineStage.Handle);

        // 主体在声明时就要已登记
        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => builder.Before("p:missing", "p:first")).Code);

        // 目标在排序时解析：未登记、跨阶段都是登记错误
        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => new PipelineBuilder().UseNamedInstance("p:first", new MiddlewareA(log), PipelineStage.Observe).After("p:first", "p:missing").Describe()).Code);
        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => new PipelineBuilder().UseNamedInstance("p:first", new MiddlewareA(log), PipelineStage.Observe).UseAt<MiddlewareC>(PipelineStage.Handle).Before("p:first", typeof(MiddlewareC).FullName!).Describe()).Code);

        // 不同类型的实例同名：按名字有歧义
        var ambiguous = new PipelineBuilder()
            .UseNamedInstance("shared", new MiddlewareA(log), PipelineStage.Observe)
            .UseNamedInstance("shared", new MiddlewareB(log), PipelineStage.Observe);
        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => ambiguous.Before("shared", "shared")).Code);

        // 按名字的约束同样参与成环检测
        builder.Before("p:first", "p:second").Before("p:second", "p:first");
        Assert.Equal(KernelErrors.PipelineCycle, Assert.Throws<FrameworkException>(() => builder.Describe()).Code);
    }

    [Fact]
    public void Describe_OrdersByStageThenPlacementThenOwnerThenRegistration()
    {
        var builder = new PipelineBuilder()
            .UseAt<MiddlewareA>(PipelineStage.Handle)
            .UseAt<MiddlewareB>(PipelineStage.Ingress, Placement.End, owner: "xihan.z")
            .UseAt<MiddlewareC>(PipelineStage.Ingress, Placement.End, owner: "xihan.a")
            .UseAt<MiddlewareD>(PipelineStage.Ingress, Placement.Beginning, owner: "xihan.z");

        var order = builder.Describe().Select(static d => d.Middleware).ToList();

        Assert.Equal([typeof(MiddlewareD), typeof(MiddlewareC), typeof(MiddlewareB), typeof(MiddlewareA)], order);
    }

    [Fact]
    public void BeforeAndAfter_ReorderWithinStage()
    {
        var builder = new PipelineBuilder()
            .UseAt<MiddlewareA>(PipelineStage.Handle)
            .UseAt<MiddlewareB>(PipelineStage.Handle)
            .UseAt<MiddlewareC>(PipelineStage.Handle)
            .Before<MiddlewareC, MiddlewareA>()
            .After<MiddlewareB, MiddlewareA>();

        var order = builder.Describe().Select(static d => d.Middleware).ToList();

        Assert.Equal([typeof(MiddlewareC), typeof(MiddlewareA), typeof(MiddlewareB)], order);
    }

    [Fact]
    public void CyclicConstraints_ThrowPipelineCycle()
    {
        var builder = new PipelineBuilder()
            .UseAt<MiddlewareA>(PipelineStage.Handle)
            .UseAt<MiddlewareB>(PipelineStage.Handle)
            .Before<MiddlewareA, MiddlewareB>()
            .Before<MiddlewareB, MiddlewareA>();

        var exception = Assert.Throws<FrameworkException>(() => builder.Describe());

        Assert.Equal(KernelErrors.PipelineCycle, exception.Code);
    }

    [Fact]
    public void CrossStageConstraint_ThrowsRegistrationError()
    {
        var builder = new PipelineBuilder()
            .UseAt<MiddlewareA>(PipelineStage.Handle)
            .UseAt<MiddlewareB>(PipelineStage.Ingress)
            .Before<MiddlewareA, MiddlewareB>();

        var exception = Assert.Throws<FrameworkException>(() => builder.Describe());

        Assert.Equal(KernelErrors.PipelineRegistration, exception.Code);
    }

    [Fact]
    public void DuplicateMiddleware_ThrowsRegistrationError()
    {
        var builder = new PipelineBuilder().UseAt<MiddlewareA>(PipelineStage.Handle);

        var exception = Assert.Throws<FrameworkException>(() => builder.UseAt<MiddlewareA>(PipelineStage.Ingress));

        Assert.Equal(KernelErrors.PipelineRegistration, exception.Code);
        Assert.Equal(KernelErrors.PipelineRegistration, Assert.Throws<FrameworkException>(() => new PipelineBuilder().Before<MiddlewareA, MiddlewareB>()).Code);
    }

    [Fact]
    public async Task Build_InvokesMiddlewareInOrderAroundTerminal()
    {
        var log = new List<string>();
        var services = new ServiceCollection()
            .AddSingleton(log)
            .AddSingleton<MiddlewareA>()
            .AddSingleton<MiddlewareB>()
            .BuildServiceProvider();
        // B 先注册但在更靠后的阶段，执行顺序必须由阶段决定
        var pipeline = new PipelineBuilder()
            .UseAt<MiddlewareB>(PipelineStage.Handle)
            .UseAt<MiddlewareA>(PipelineStage.Ingress)
            .Build(context =>
            {
                log.Add("terminal");
                context.SetOutcome(Result.Success());
                return ValueTask.CompletedTask;
            });

        var context = App.CreateContext(services, CancellationToken.None);
        await pipeline(context);

        Assert.Equal(["enter:A", "enter:B", "terminal", "exit:B", "exit:A"], log);
        Assert.True(context.FindOutcome().ValueOrThrow().IsSuccess);
    }

    [Fact]
    public void Dump_PrintsStageAndTypePerLine()
    {
        var dump = new PipelineBuilder()
            .UseAt<MiddlewareA>(PipelineStage.Egress)
            .UseAt<MiddlewareB>(PipelineStage.Ingress)
            .Dump();

        Assert.Equal(
            $"ingress      {typeof(MiddlewareB).FullName}\negress       {typeof(MiddlewareA).FullName}\n",
            dump);
    }

    [Fact]
    public void Use_DefaultsToTransactionStage()
    {
        var descriptor = Assert.Single(new PipelineBuilder().Use<MiddlewareD>().Describe());

        Assert.Equal(PipelineStage.Transaction, descriptor.Stage);
        Assert.Equal(PipelineBuilder.AppOwner, descriptor.Owner);
    }

    [Fact]
    public void Describe_ReportsEveryMemberOfARegistration()
    {
        var log = new List<string>();
        var builder = new PipelineBuilder()
            .UseAt<MiddlewareA>(PipelineStage.Handle, Placement.Beginning, owner: "xihan.a")
            .UseAt<MiddlewareB>(PipelineStage.Handle, Placement.End, owner: "xihan.b")
            .UseNamedInstance("p:first", new MiddlewareC(log), PipelineStage.Observe, Placement.End, owner: "xihan.plugins.p")
            .After<MiddlewareB, MiddlewareA>();

        var descriptors = builder.Describe();

        var named = descriptors[0];
        Assert.Equal((typeof(MiddlewareC), PipelineStage.Observe, Placement.End, "xihan.plugins.p", "p:first"), (named.Middleware, named.Stage, named.Placement, named.Owner, named.Name));
        var first = descriptors[1];
        Assert.Equal((typeof(MiddlewareA), PipelineStage.Handle, Placement.Beginning, "xihan.a", null), (first.Middleware, first.Stage, first.Placement, first.Owner, first.Name));
        Assert.Empty(first.After);
        var second = descriptors[2];
        Assert.Equal((typeof(MiddlewareB), "xihan.b"), (second.Middleware, second.Owner));
        Assert.Equal([typeof(MiddlewareA)], second.After);
        Assert.Empty(second.Before);

        // 记录是初始化器形状：with 改一项、其余照旧，相等按全部成员比
        var moved = first with { Stage = PipelineStage.Egress };
        Assert.Equal((typeof(MiddlewareA), PipelineStage.Egress, "xihan.a"), (moved.Middleware, moved.Stage, moved.Owner));
        Assert.NotEqual(first, moved);
        Assert.Equal(first, moved with { Stage = PipelineStage.Handle });
    }

    [Theory]
    [InlineData(typeof(MiddlewareDescriptor))]
    [InlineData(typeof(BindingValue))]
    public void DataRecords_HaveNoPositionalConstructorOrDeconstruct(Type type)
    {
        // 位置构造与 Deconstruct 的签名随成员数变：正式版之后加成员就是破坏，所以两个记录只留无参构造加初始化成员（ADR-0267）
        var constructor = Assert.Single(type.GetConstructors());
        Assert.Empty(constructor.GetParameters());
        Assert.Null(type.GetMethod("Deconstruct"));
    }
}
