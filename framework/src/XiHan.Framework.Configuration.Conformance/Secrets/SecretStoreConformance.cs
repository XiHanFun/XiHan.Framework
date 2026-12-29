// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Configuration.Abstractions;
using XiHan.Framework.Configuration.Abstractions.Secrets;
using XiHan.Framework.Primitives;
using Xunit;

namespace XiHan.Framework.Configuration.Conformance.Secrets;

/// <summary>
/// <see cref="ISecretStore"/> 的一致性套件
/// </summary>
/// <remarks>
/// 继承并实现 <see cref="CreateFixtureAsync"/>，全部用例随之执行
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class SecretStoreConformance
{
    /// <summary>
    /// 创建夹具
    /// </summary>
    /// <remarks>
    /// 每个用例调用一次
    /// </remarks>
    /// <returns>被测密钥库与写入密钥的钩子</returns>
    protected abstract Task<SecretStoreFixture> CreateFixtureAsync();

    /// <summary>
    /// 用例 1：批量读取逐项返回且顺序一致
    /// </summary>
    /// <remarks>
    /// 重复项各自作答，不存在的项是 NOTFOUND，空集合返回空。值的文本表示被遮蔽
    /// </remarks>
    [Fact]
    public async Task Get_ReturnsPerItemInOrder_AndMissingIsNotFound()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        var prefix = "conformance/" + Guid.NewGuid().ToString("N")[..8];
        var present = new SecretName(prefix + "/db-password");
        var missing = new SecretName(prefix + "/missing");
        await fixture.PutAsync(present, "s3cr3t", CancellationToken.None).ConfigureAwait(false);

        // 逐项结果与入参同序、等长：键在入参里，按下标对应
        var lookups = await fixture.Store.GetAsync([present, missing, present], CancellationToken.None).ConfigureAwait(false);
        Assert.Equal(3, lookups.Count);
        Assert.Equal("s3cr3t", lookups[0].ValueOrThrow().Value);
        Assert.Equal(ConfigurationErrors.SecretNotFound, lookups[1].Error?.Code);
        Assert.Equal("s3cr3t", lookups[2].ValueOrThrow().Value);
        Assert.Equal(SecretValue.Redacted, lookups[0].ValueOrThrow().ToString());
        Assert.Empty(await fixture.Store.GetAsync([], CancellationToken.None).ConfigureAwait(false));
    }

    /// <summary>
    /// 用例 2：覆盖后读到新值
    /// </summary>
    [Fact]
    public async Task Get_AfterOverwrite_ReturnsNewValue()
    {
        var fixture = await CreateFixtureAsync().ConfigureAwait(false);
        var name = new SecretName("conformance/" + Guid.NewGuid().ToString("N")[..8] + "/token");
        await fixture.PutAsync(name, "one", CancellationToken.None).ConfigureAwait(false);
        await fixture.PutAsync(name, "two", CancellationToken.None).ConfigureAwait(false);
        Assert.Equal("two", (await fixture.Store.GetAsync(name, CancellationToken.None).ConfigureAwait(false)).ValueOrThrow().Value);
    }
}
