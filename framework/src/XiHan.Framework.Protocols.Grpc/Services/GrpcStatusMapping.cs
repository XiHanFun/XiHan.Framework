// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Grpc.Core;
using XiHan.Framework.Hosting.AspNetCore;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Grpc.Services;

/// <summary>
/// 错误码的 KIND 段 → gRPC 状态码
/// </summary>
internal static class GrpcStatusMapping
{
    /// <summary>
    /// 映射
    /// </summary>
    /// <remarks>
    /// VALIDATION → InvalidArgument，NOTFOUND → NotFound，CONFLICT → Aborted，DENIED → PermissionDenied（未认证、凭据无效与需要二次验证 → Unauthenticated），UNAVAILABLE → Unavailable，TIMEOUT → DeadlineExceeded，CANCELLED → Cancelled，其他 → Internal
    /// </remarks>
    /// <param name="error">操作返回的错误</param>
    /// <returns>对应的 gRPC 状态码</returns>
    public static StatusCode StatusCodeFor(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Kind switch
        {
            "VALIDATION" => StatusCode.InvalidArgument,
            "NOTFOUND" => StatusCode.NotFound,
            "CONFLICT" => StatusCode.Aborted,
            // 认证失败（未认证、凭据无效）与需要二次验证的判定与 HTTP 的 401 同一处（ADR-0365）
            "DENIED" => ProblemResponse.IsAuthenticationFailure(error) || ProblemResponse.IsStepUpRequired(error) ? StatusCode.Unauthenticated : StatusCode.PermissionDenied,
            "UNAVAILABLE" => StatusCode.Unavailable,
            "TIMEOUT" => StatusCode.DeadlineExceeded,
            "CANCELLED" => StatusCode.Cancelled,
            _ => StatusCode.Internal,
        };
    }
}
