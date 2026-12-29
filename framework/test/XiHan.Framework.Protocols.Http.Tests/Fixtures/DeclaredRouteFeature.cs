// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Kernel;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Operations;
using XiHan.Framework.Primitives;
using XiHan.Framework.Primitives.Manifests;

namespace XiHan.Framework.Protocols.Http.Tests.Fixtures;

/// <summary>
/// 三个自己声明了 HTTP 路由的操作
/// </summary>
/// <remarks>
/// <c>open-v1.find-order</c> 与 <c>orders.create</c> 只写模板，<c>orders.complete</c> 写了方法与路由参数
/// </remarks>
internal sealed class DeclaredRouteFeature : IFeature
{
    /// <inheritdoc />
    public Manifest Manifest { get; } = new()
    {
        Id = "xihan.test.declared-routes",
        Package = "XiHan.Framework.Protocols.Http.Tests",
        Version = FrameworkInfo.Version,
        Primitives = 1,
        Stability = Stability.Preview,
        Kind = ManifestKind.Capability,
        Requires = [new CapabilityRequirement(KernelCapabilities.Hosting, KernelCapabilities.Version)],
        Entry = typeof(DeclaredRouteFeature).FullName,
    };

    /// <inheritdoc />
    public void Configure(FeatureContext context)
    {
        Add(context, new OperationContract("open-v1.find-order") { Expose = Expose.Http, IsReadOnly = true, HttpRoute = "/open/v1/find-order" });
        Add(context, new OperationContract("orders.create") { Expose = Expose.Http, HttpRoute = "/open/v1/place-order" });
        Add(context, new OperationContract("orders.complete") { Expose = Expose.Http, HttpRoute = "PUT /orders/{id}/done" });
    }

    /// <summary>
    /// 以订单请求登记一个操作
    /// </summary>
    private static void Add(FeatureContext context, OperationContract contract)
        => context.AddOperation<OrdersOperation, OrderRequest, OrderReply>(contract, OrdersJsonContext.Default.OrderRequest, OrdersJsonContext.Default.OrderReply);
}
