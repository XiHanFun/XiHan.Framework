// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Protocols.Grpc.Methods;

namespace XiHan.Framework.Protocols.Grpc.Services;

/// <summary>
/// gRPC 服务端需要一个服务类型来挂方法
/// </summary>
/// <remarks>
/// 操作的方法由 <see cref="OperationMethodProvider"/> 动态绑定到这个空类型上，它本身没有成员
/// </remarks>
internal sealed class OperationsGrpcService
{
}
