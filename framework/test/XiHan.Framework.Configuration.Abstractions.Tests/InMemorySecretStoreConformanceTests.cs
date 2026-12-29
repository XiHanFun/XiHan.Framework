// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Configuration.Abstractions.Secrets;
using XiHan.Framework.Configuration.Conformance.Secrets;

namespace XiHan.Framework.Configuration.Abstractions.Tests;

/// <summary>
/// 让进程内密钥库跑完整套 <see cref="SecretStoreConformance"/> 用例，同时验证套件本身
/// </summary>
public sealed class InMemorySecretStoreConformanceTests : SecretStoreConformance
{
    /// <summary>
    /// 进程内夹具
    /// </summary>
    private sealed class Fixture : SecretStoreFixture
    {
        /// <summary>
        /// 被测密钥库
        /// </summary>
        private readonly InMemorySecretStore _store = new();

        /// <inheritdoc />
        public override ISecretStore Store => _store;

        /// <inheritdoc />
        public override Task PutAsync(SecretName name, string value, CancellationToken cancellationToken)
        {
            _store.Put(name, value);
            return Task.CompletedTask;
        }
    }

    /// <inheritdoc />
    protected override Task<SecretStoreFixture> CreateFixtureAsync() => Task.FromResult<SecretStoreFixture>(new Fixture());
}
