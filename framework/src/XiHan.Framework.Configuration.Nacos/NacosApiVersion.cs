// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Primitives;

namespace XiHan.Framework.Configuration.Nacos;

/// <summary>
/// 客户端调用的 Nacos HTTP 接口版本
/// </summary>
/// <remarks>
/// Nacos 1.x、2.x 只有 v1 的配置接口，3.2 起的主发行包去掉了 v1、只有 v3 的客户端接口（ADR-0374）。缺省 <see cref="Auto"/> 逐个地址探测；服务端版本确定、或地址经网关只放行部分路径时写死
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public enum NacosApiVersion
{
    /// <summary>
    /// 逐个地址探测
    /// </summary>
    /// <remarks>
    /// 第一次向某个地址发请求之前，不带凭据 <c>GET</c> 它上下文路径下的 <c>/v3/admin/core/state/liveness</c>：2xx 且应答是 v3 的 <c>{code, message, data}</c> 信封为 <see cref="V3"/>，404 为 <see cref="V1"/>；其余状态与应答这一次按该地址不可达处理，下次再探测。探测结果在客户端的生命期内按地址记住
    /// </remarks>
    Auto = 0,

    /// <summary>
    /// v1 配置接口（Nacos 1.x、2.x）
    /// </summary>
    /// <remarks>
    /// 取配置 <c>/v1/cs/configs</c>、长轮询监听 <c>/v1/cs/configs/listener</c>、登录 <c>/v1/auth/login</c>
    /// </remarks>
    V1 = 1,

    /// <summary>
    /// v3 客户端接口（Nacos 3.x）
    /// </summary>
    /// <remarks>
    /// 取配置 <c>/v3/client/cs/config</c>、登录 <c>/v3/auth/user/login</c>。没有 HTTP 的监听接口（3.x 只经 gRPC 长连接推送变化）：带已知版本取值时取一次配置、与它的 MD5 比较，不阻塞
    /// </remarks>
    V3 = 3,
}
