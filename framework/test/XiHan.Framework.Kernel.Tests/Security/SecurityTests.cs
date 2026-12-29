// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using XiHan.Framework.Kernel.Hosting;
using XiHan.Framework.Kernel.Security;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Kernel.Tests.Security;

/// <summary>
/// 安全原语的行为
/// </summary>
/// <remarks>
/// 资源名解析、主体声明查询、上下文中的安全上下文读写、有界权限注册表与授权结果转换
/// </remarks>
public sealed class SecurityTests
{
    /// <summary>
    /// 空容器
    /// </summary>
    /// <remarks>
    /// 这些测试只需要一个服务提供器来创建上下文
    /// </remarks>
    private static readonly ServiceProvider _services = new ServiceCollection().BuildServiceProvider();

    [Fact]
    public void ResourceName_ParsesAndFormats()
    {
        var name = ResourceName.Parse("xrn:cn:orders:t-42:order/1001");

        Assert.Equal("cn", name.Partition);
        Assert.Equal("orders", name.Service);
        Assert.Equal("t-42", name.Tenant);
        Assert.Equal("order", name.Type);
        Assert.Equal("1001", name.Id);
        Assert.Equal("xrn:cn:orders:t-42:order/1001", name.ToString());
        Assert.True(ResourceName.TryParse("xrn:cn:orders::order/global", out var global));
        Assert.Null(global.Tenant);
        Assert.Equal("xrn:cn:orders::order/global", global.ToString());
        Assert.False(ResourceName.TryParse("arn:cn:orders:t:order/1", out _));
        Assert.Throws<ArgumentException>(() => ResourceName.Parse("xrn:cn:orders"));
    }

    [Fact]
    public void ResourceName_Construction_ValidatesEverySegment_AndGlobalTenantIsNull()
    {
        // 构造与解析同一套文法：构造不出解析不回去的资源名
        Assert.Equal("xrn:cn:shop::order/1", new ResourceName("cn", "shop", null, "order", "1").ToString());
        Assert.Throws<ArgumentException>(() => new ResourceName("cn", "shop", string.Empty, "order", "1"));
        Assert.Throws<ArgumentException>(() => new ResourceName("CN", "shop", null, "order", "1"));
        Assert.Throws<ArgumentException>(() => new ResourceName("cn", "shop", "-acme", "order", "1"));
        Assert.Throws<ArgumentException>(() => new ResourceName("cn", "shop", null, "Order", "1"));
        Assert.Throws<ArgumentException>(() => new ResourceName("cn", "shop", null, "order", "a/b"));
        Assert.Throws<ArgumentNullException>(() => new ResourceName(null!, "shop", null, "order", "1"));
        var name = new ResourceName("cn", "shop", "acme", "order", "1");
        Assert.Throws<ArgumentException>(() => name with { Service = "bad service" });
    }

    [Fact]
    public void Principal_AnonymousHasNoId_AndAuthenticatedNeedsIdAndScheme()
    {
        Assert.Null(Principal.Anonymous.Id);
        Assert.Null(Principal.Anonymous.AuthenticationScheme);
        Assert.False(Principal.Anonymous.IsAuthenticated);
        Assert.False((Principal.Anonymous with { Claims = [new("role", "admin")] }).IsAuthenticated);

        var alice = new Principal("alice", "jwt");
        Assert.True(alice.IsAuthenticated);
        Assert.Equal("alice", alice.Id);
        Assert.Throws<ArgumentException>(() => new Principal(string.Empty, "jwt"));
        Assert.Throws<ArgumentException>(() => new Principal("alice", " "));
    }

    [Theory]
    [InlineData("acme")]
    [InlineData("acme.cn")]
    [InlineData("t_42")]
    [InlineData("a-01.x_y")]
    [InlineData("0")]
    public void ResourceName_TenantSegment_AcceptsEveryTenantIdShape(string tenant)
    {
        // 租户段与 RFC-0007 的租户 ID 同一文法：点、下划线、连字符都能原样往返
        var text = new ResourceName("cn", "shop", tenant, "order", "42").ToString();

        Assert.True(ResourceName.TryParse(text, out var parsed));
        Assert.Equal(tenant, parsed.Tenant);
        Assert.Equal("order", parsed.Type);
        Assert.Equal(text, parsed.ToString());
        Assert.Equal(new string('t', 64), ResourceName.Parse($"xrn:cn:shop:{new string('t', 64)}:order/1").Tenant);
    }

    [Theory]
    [InlineData("xrn:cn:shop:-acme:order/1")]
    [InlineData("xrn:cn:shop:.acme:order/1")]
    [InlineData("xrn:cn:shop:_acme:order/1")]
    [InlineData("xrn:cn:shop:ac me:order/1")]
    [InlineData("xrn:cn:shop:ac/me:order/1")]
    [InlineData("xrn:CN:shop:acme:order/1")]
    [InlineData("xrn:cn:shop:acme:Order/1")]
    // 租户段只有小写（ADR-0196），整个资源名整串匹配：结尾的换行不被 $ 放过
    [InlineData("xrn:cn:shop:Acme:order/1")]
    [InlineData("xrn:cn:shop:acme:order/1\n")]
    public void ResourceName_RejectsSegmentsOutsideTheGrammar(string text)
    {
        Assert.False(ResourceName.TryParse(text, out _));
        Assert.Throws<ArgumentException>(() => ResourceName.Parse(text));
        Assert.False(ResourceName.TryParse($"xrn:cn:shop:{new string('t', 65)}:order/1", out _));
    }

    [Theory]
    [InlineData("Acme")]
    [InlineData("acme\n")]
    public void ResourceName_TenantSegment_RejectsUppercaseAndTrailingNewline(string tenant)
    {
        Assert.Throws<ArgumentException>(() => new ResourceName("cn", "shop", tenant, "order", "42"));
    }

    [Fact]
    public void Principal_ClaimsHelpers()
    {
        var principal = new Principal("u-1", "jwt") { Claims = [new("role", "admin"), new("role", "ops")] };

        Assert.True(principal.IsAuthenticated);
        Assert.False(Principal.Anonymous.IsAuthenticated);
        Assert.Equal(["admin", "ops"], principal.ClaimValues("role"));
        Assert.True(principal.HasClaim("role", "ops"));
        Assert.False(principal.HasClaim("role", "root"));
    }

    [Fact]
    public void SecurityContext_DefaultsToAnonymousAndCanBeReplaced()
    {
        var context = App.CreateContext(_services, CancellationToken.None);

        Assert.Same(SecurityContext.Anonymous, context.GetSecurity());

        context.SetSecurity(new SecurityContext { Principal = new Principal("u-1", "jwt"), Tenant = null });
        context.SetTenant(new TenantContext { Id = "t-42" });

        Assert.Equal("u-1", context.GetSecurity().Principal.Id);
        Assert.Equal("t-42", context.GetSecurity().Tenant!.Id);
        Assert.Throws<ArgumentException>(() => new TenantContext { Id = " " });
    }

    [Fact]
    public void SecurityContext_IsBuiltByInitializer_ValidatesThePrincipal_AndWithKeepsTheRest()
    {
        var alice = new Principal("alice", "jwt");

        // 无租户要写明 Tenant = null；匿名上下文是匿名主体加无租户
        var platform = new SecurityContext { Principal = alice, Tenant = null };
        Assert.Null(platform.Tenant);
        Assert.Same(Principal.Anonymous, SecurityContext.Anonymous.Principal);
        Assert.Null(SecurityContext.Anonymous.Tenant);

        // with 只换给出的成员，相等按全部成员比
        var scoped = platform with { Tenant = new TenantContext { Id = "acme", DisplayName = "Acme" } };
        Assert.Same(alice, scoped.Principal);
        Assert.Equal(new SecurityContext { Principal = alice, Tenant = new TenantContext { Id = "acme", DisplayName = "Acme" } }, scoped);
        Assert.NotEqual(platform, scoped);
        var bob = scoped with { Principal = new Principal("bob", "jwt") };
        Assert.Equal(("bob", "acme"), (bob.Principal.Id, bob.Tenant?.Id));

        // 初始化器在设值时校验，with 走同一校验
        Assert.Throws<ArgumentNullException>(() => new SecurityContext { Principal = null!, Tenant = null });
        Assert.Throws<ArgumentNullException>(() => scoped with { Principal = null! });
    }

    [Fact]
    public void TenantContext_IsBuiltByInitializer_AndRejectsABlankId()
    {
        var tenant = new TenantContext { Id = "acme" };

        Assert.Equal("acme", tenant.Id);
        Assert.Null(tenant.DisplayName);
        Assert.Equal(new TenantContext { Id = "acme", DisplayName = "Acme" }, tenant with { DisplayName = "Acme" });
        Assert.NotEqual(tenant, tenant with { DisplayName = "Acme" });
        Assert.Equal("globex", (tenant with { Id = "globex" }).Id);

        // 初始化器在设值时校验，with 走同一校验
        Assert.Throws<ArgumentException>(() => new TenantContext { Id = string.Empty });
        Assert.Throws<ArgumentException>(() => new TenantContext { Id = null! });
        Assert.Throws<ArgumentException>(() => tenant with { Id = " " });
    }

    [Theory]
    [InlineData(typeof(SecurityContext), new[] { nameof(SecurityContext.Principal), nameof(SecurityContext.Tenant) })]
    [InlineData(typeof(TenantContext), new[] { nameof(TenantContext.Id) })]
    public void ContextRecords_HaveNoPositionalConstructorOrDeconstruct(Type type, string[] required)
    {
        // 位置构造与 Deconstruct 的签名随成员数变：正式版之后加成员就是破坏，所以两个记录只留无参构造加初始化成员（ADR-0288）
        var constructor = Assert.Single(type.GetConstructors());
        Assert.Empty(constructor.GetParameters());
        Assert.Null(type.GetMethod("Deconstruct"));

        // 必填的只有这几项：以后加的成员都是可选的，已有的构造处不用改；安全上下文的租户可以是 null 但必须写出来，换主体时不会漏带租户（ADR-0290）
        Assert.Equal(required.Order(StringComparer.Ordinal), type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(static p => p.IsDefined(typeof(RequiredMemberAttribute), inherit: false)).Select(static p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PermissionRegistry_IsBoundedAndRejectsDuplicates()
    {
        var registry = new PermissionRegistry(capacity: 2);

        Assert.True(registry.Add("xihan.test.orders", new PermissionDefinition("orders.order.read", "读取订单")).IsSuccess);
        Assert.Equal(KernelErrors.DuplicatePermission, registry.Add("xihan.test.orders", new PermissionDefinition("orders.order.read", "重复")).Error!.Code);
        Assert.True(registry.Add("xihan.test.orders", new PermissionDefinition("orders.order.write", "写入订单")).IsSuccess);
        Assert.Equal(KernelErrors.PermissionRegistryFull, registry.Add("xihan.test.orders", new PermissionDefinition("orders.order.delete", "删除")).Error!.Code);
        Assert.Equal(2, registry.Count);
        Assert.Equal("读取订单", registry.Find("orders.order.read").ValueOrThrow().DisplayName);
        Assert.False(registry.Find("nope.nope").HasValue);
        Assert.Equal(["orders.order.read", "orders.order.write"], registry.All().Select(static p => p.Code));
        Assert.Throws<ArgumentException>(() => new PermissionDefinition("Orders.Read", "大写"));
        Assert.Throws<ArgumentException>(() => new PermissionDefinition("orders", "单段"));
    }

    [Fact]
    public void PermissionRegistry_AddRange_RegistersAllOrNothing()
    {
        var registry = new PermissionRegistry(capacity: 3);
        static PermissionDefinition Define(string code) => new(code, code);

        // 同批重复、与已登记的重复、整批超出容量：返回第一项的失败，注册表不变
        Assert.Equal(KernelErrors.DuplicatePermission, registry.AddRange("xihan.test.orders", [Define("orders.read"), Define("orders.read")]).Error?.Code);
        Assert.Equal(0, registry.Count);
        Assert.True(registry.AddRange("xihan.test.orders", [Define("orders.read"), Define("orders.write")]).IsSuccess);
        var duplicated = registry.AddRange("xihan.test.orders", [Define("orders.delete"), Define("orders.write")]);
        Assert.Equal(KernelErrors.DuplicatePermission, duplicated.Error?.Code);
        Assert.Equal("orders.write", duplicated.Error?.Details?["code"]);
        Assert.False(registry.Find("orders.delete").HasValue);
        Assert.Equal(KernelErrors.PermissionRegistryFull, registry.AddRange("xihan.test.orders", [Define("orders.delete"), Define("orders.export")]).Error?.Code);
        Assert.Equal(2, registry.Count);

        Assert.True(registry.AddRange("xihan.test.orders", []).IsSuccess);
        Assert.Throws<ArgumentException>(() => registry.AddRange("xihan.test.orders", [Define("orders.delete"), null!]));
        Assert.Equal(2, registry.Count);
    }

    [Fact]
    public void PermissionRegistry_RemoveOwnedBy_WithdrawsOnlyThatOwnersCodes()
    {
        var registry = new PermissionRegistry();
        static PermissionDefinition Define(string code) => new(code, code);
        Assert.True(registry.AddRange("xihan.test.plugin", [Define("echoes.read"), Define("echoes.write")]).IsSuccess);
        Assert.True(registry.Add("xihan.test.host", Define("hosts.manage")).IsSuccess);

        Assert.Equal(2, registry.RemoveOwnedBy("xihan.test.plugin"));

        Assert.Equal(["hosts.manage"], registry.All().Select(static p => p.Code));
        Assert.Equal(0, registry.RemoveOwnedBy("xihan.test.plugin"));
        // 撤回之后同一个码可以再登记，换了归属也可以
        Assert.True(registry.Add("xihan.test.other", Define("echoes.read")).IsSuccess);
        Assert.Throws<ArgumentException>(() => registry.RemoveOwnedBy(""));
        Assert.Throws<ArgumentException>(() => registry.Add(" ", Define("echoes.copy")));
    }

    [Fact]
    public async Task AuthorizationDecision_ConvertsToResult()
    {
        Assert.True(AuthorizationDecision.Allow().ToResult().IsSuccess);
        Assert.Equal("SECURITY_DENIED_002", AuthorizationDecision.Deny(Error.Literal("SECURITY_DENIED_002", "Denied.")).ToResult().Error!.Code);
        Assert.False(default(AuthorizationDecision).IsAllowed);

        IPolicy policy = new DenyAll();
        var result = (await policy.EvaluateAsync(new AuthorizationRequest(SecurityContext.Anonymous, "orders.create"), CancellationToken.None)).ValueOrThrow();
        Assert.False(result.IsAllowed);
        Assert.Throws<ArgumentException>(() => new AuthorizationRequest(SecurityContext.Anonymous, " "));
    }

    /// <summary>
    /// 拒绝一切请求的策略
    /// </summary>
    private sealed class DenyAll : IPolicy
    {
        /// <summary>
        /// 策略名
        /// </summary>
        public string Name => "deny-all";

        /// <summary>
        /// 总是拒绝
        /// </summary>
        public ValueTask<Result<AuthorizationDecision>> EvaluateAsync(AuthorizationRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult(Result.Success(AuthorizationDecision.Deny(Error.Literal("SECURITY_DENIED_002", "deny-all"))));
    }
}
