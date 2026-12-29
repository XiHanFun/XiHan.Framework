// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 协议端口
/// </summary>
internal sealed record PortSettings
{
    /// <summary>
    /// HTTP 端口
    /// </summary>
    public int Http { get; set; } = 8080;

    /// <summary>
    /// gRPC（h2c）端口
    /// </summary>
    /// <remarks>
    /// 没有时不暴露
    /// </remarks>
    public int? Grpc { get; set; }
}
