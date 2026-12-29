// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Observability.OpenTelemetry;

/// <summary>
/// OTLP 的传输协议
/// </summary>
[ApiLevel(Stability.Stable, "5.0")]
public enum OtlpProtocol
{
    /// <summary>
    /// gRPC（默认端口 4317）
    /// </summary>
    Grpc = 0,

    /// <summary>
    /// HTTP + protobuf（默认端口 4318）
    /// </summary>
    HttpProtobuf = 1,
}
