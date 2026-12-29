// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Primitives.Tests.Identifiers;

/// <summary>
/// <see cref="TypedId{TTag, TValue}"/> 的行为：同标签同值相等、不同标签是不同类型、文本形式取底层值
/// </summary>
public sealed class TypedIdTests
{
    /// <summary>
    /// 标签类型样例：订单
    /// </summary>
    private sealed class Order;

    /// <summary>
    /// 标签类型样例：客户
    /// </summary>
    private sealed class Customer;

    [Fact]
    public void SameTagAndValue_AreEqual()
    {
        var id = Guid.NewGuid();

        Assert.Equal(new TypedId<Order, Guid>(id), new TypedId<Order, Guid>(id));
        Assert.NotEqual(new TypedId<Order, Guid>(id), new TypedId<Order, Guid>(Guid.NewGuid()));
    }

    [Fact]
    public void DifferentTags_AreDifferentTypes()
    {
        var id = Guid.NewGuid();
        object order = new TypedId<Order, Guid>(id);
        object customer = new TypedId<Customer, Guid>(id);

        Assert.NotEqual(order, customer);
        Assert.IsAssignableFrom<ITypedId<Guid>>(order);
    }

    [Fact]
    public void ToString_UsesUnderlyingValue()
    {
        Assert.Equal("1001", new TypedId<Order, long>(1001).ToString());
    }
}
