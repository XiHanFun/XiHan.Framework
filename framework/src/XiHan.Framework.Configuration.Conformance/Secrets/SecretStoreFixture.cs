// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Configuration.Abstractions.Secrets;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Conformance.Secrets;

/// <summary>
/// 密钥库套件的夹具：被测密钥库与写入密钥的钩子
/// </summary>
[ApiLevel(Stability.Preview, "5.0")]
public abstract class SecretStoreFixture
{
    /// <summary>
    /// 被测密钥库
    /// </summary>
    public abstract ISecretStore Store { get; }

    /// <summary>
    /// 写入（创建或覆盖）一个密钥
    /// </summary>
    /// <remarks>
    /// 返回后密钥库应能读到
    /// </remarks>
    /// <param name="name">密钥名</param>
    /// <param name="value">密钥的明文</param>
    /// <param name="cancellationToken">取消令牌</param>
    public abstract Task PutAsync(SecretName name, string value, CancellationToken cancellationToken);
}
