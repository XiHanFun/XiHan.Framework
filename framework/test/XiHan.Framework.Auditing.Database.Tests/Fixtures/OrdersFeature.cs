// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;
using XiHan.Framework.Testing;

namespace XiHan.Framework.Auditing.Database.Tests.Fixtures;

/// <summary>
/// 登记一个声明了权限的创建操作的测试特性：默认选择规则下它的调用会被审计
/// </summary>
internal sealed class OrdersFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = TestManifests.Create("xihan.test.orders", requires: ["kernel.hosting@1"], kind: ManifestKind.Capability);

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        context.AddPermission(new PermissionDefinition("orders.write", "Write orders"));
        // 契约上的权限只用来给审计分类：Authorize 阶段放一个放行的替身，不验授权（ADR-0217）
        context.AddMiddleware<PassThroughAuthorization>(PipelineStage.Authorize);
        context.AddOperation<CreateOrder, CreateOrderRequest, OrderResponse>(new(CreateOrder.Id) { Permission = "orders.write" }, OrdersJsonContext.Default.CreateOrderRequest, OrdersJsonContext.Default.OrderResponse);
    }
}
