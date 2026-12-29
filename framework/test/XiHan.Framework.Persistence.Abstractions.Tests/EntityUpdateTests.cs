// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Linq.Expressions;
using XiHan.Framework.Persistence.Abstractions.Repositories;

namespace XiHan.Framework.Persistence.Abstractions.Tests;

/// <summary>
/// <see cref="EntityUpdate{TEntity}"/>：列的次序与类型、不能设置的属性、访问者
/// </summary>
public sealed class EntityUpdateTests
{
    [Fact]
    public void Accept_HandsOverEveryColumnInOrder_WithItsOwnType()
    {
        var update = new EntityUpdate<Widget>()
            .Set(static w => w.Name, "next")
            .Set(static w => w.Rank, static w => w.Rank + 1);
        var visitor = new RecordingUpdateVisitor<Widget>();

        update.Accept(visitor);

        Assert.Equal([nameof(Widget.Name), nameof(Widget.Rank)], update.Properties);
        Assert.Equal(["Name:String=next", "Rank:Int32:w => (w.Rank + 1)"], visitor.Columns);
    }

    [Fact]
    public void Set_TakesNullAsAValue()
    {
        var update = new EntityUpdate<Widget>().Set(static w => w.Name, null!);
        var visitor = new RecordingUpdateVisitor<Widget>();

        update.Accept(visitor);

        Assert.Equal(["Name:String="], visitor.Columns);
    }

    [Fact]
    public void Set_RejectsAnythingButADirectWritableProperty()
    {
        var update = new EntityUpdate<Widget>();

        Assert.Throws<ArgumentException>(() => update.Set(static w => w.Name.Length, 1));
        Assert.Throws<ArgumentException>(() => update.Set(static w => w.Rank + 1, 1));
        // 类型对不上时编译器会补一层转换，列的类型就不对了
        Assert.Throws<ArgumentException>(() => update.Set<object>(static w => w.Rank, 1));
        Assert.Throws<ArgumentNullException>(() => update.Set(static w => w.Rank, (Expression<Func<Widget, int>>)null!));
        Assert.Empty(update.Properties);
    }

    [Fact]
    public void Set_RejectsTheSamePropertyTwice()
    {
        var update = new EntityUpdate<Widget>().Set(static w => w.Rank, 1);

        Assert.Throws<ArgumentException>(() => update.Set(static w => w.Rank, static w => w.Rank + 1));
    }

    [Fact]
    public void Set_RejectsPropertiesMaintainedByTheRepository()
    {
        var update = new EntityUpdate<AuditedWidget>();

        Assert.Throws<ArgumentException>(() => update.Set(static w => w.Id, Guid.Empty));
        Assert.Throws<ArgumentException>(() => update.Set(static w => w.TenantId, "acme"));
        Assert.Throws<ArgumentException>(() => update.Set(static w => w.CreatedAt, DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentException>(() => update.Set(static w => w.ModifiedAt, null));
        Assert.Throws<ArgumentException>(() => update.Set(static w => w.ConcurrencyStamp, "stamp"));
        Assert.Throws<ArgumentException>(() => update.Set(static w => w.IsDeleted, true));
        Assert.Throws<ArgumentException>(() => update.Set(static w => w.DeletedAt, null));
        Assert.Empty(update.Properties);
    }
}
