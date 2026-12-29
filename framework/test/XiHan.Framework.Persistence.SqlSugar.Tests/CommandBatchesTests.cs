// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using SqlSugar;

namespace XiHan.Framework.Persistence.SqlSugar.Tests;

/// <summary>
/// 一条命令能带的行数与分段
/// </summary>
/// <remarks>
/// 写入的行数按库的参数预算除以列数、不超过 500 行、至少一行；分段按顺序、每段不超过给定行数（ADR-0371）
/// </remarks>
public sealed class CommandBatchesTests
{
    [Theory]
    [InlineData(DbType.SqlServer, 7, 285)]
    [InlineData(DbType.SqlServer, 3, 500)]
    [InlineData(DbType.SqlServer, 5000, 1)]
    [InlineData(DbType.PostgreSQL, 7, 500)]
    [InlineData(DbType.PostgreSQL, 200, 300)]
    [InlineData(DbType.MySql, 7, 500)]
    [InlineData(DbType.Oracle, 7, 500)]
    [InlineData(DbType.Sqlite, 7, 71)]
    [InlineData(DbType.Sqlite, 1, 500)]
    [InlineData(DbType.Dm, 7, 285)]
    public void RowsPerWrite_DividesTheParameterBudgetByTheColumns_WithinOneToMaxRows(DbType dbType, int columns, int expected)
        => Assert.Equal(expected, CommandBatches.RowsPerWrite(dbType, columns));

    [Fact]
    public void RowsPerWrite_KeepsEveryCommandWithinTheSqlServerLimit()
    {
        // SQL Server 一次请求最多 2100 个参数，每行最多每列一个
        foreach (var columns in Enumerable.Range(1, 3000))
        {
            Assert.InRange(CommandBatches.RowsPerWrite(DbType.SqlServer, columns) * columns, 1, Math.Max(2000, columns));
        }
    }

    [Fact]
    public void Split_KeepsOrder_AndNoSegmentExceedsTheSize()
    {
        var items = Enumerable.Range(0, 1201).ToList();

        var segments = CommandBatches.Split(items, 500).ToList();

        Assert.Equal([500, 500, 201], segments.Select(static s => s.Count));
        Assert.Equal(items, segments.SelectMany(static s => s));
    }

    [Fact]
    public void Split_ReturnsTheSameList_WhenItFits()
    {
        var items = Enumerable.Range(0, 500).ToList();

        Assert.Same(items, Assert.Single(CommandBatches.Split(items, 500)));
    }
}
