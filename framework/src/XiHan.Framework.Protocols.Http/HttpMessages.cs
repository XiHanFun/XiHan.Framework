// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Protocols.Http;

/// <summary>
/// HTTP 协议适配器的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，特性装配时注册 <see cref="Catalog"/>；目前都是 OpenAPI 文档里由生成器统一写的文案（ADR-0052）
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class HttpMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "protocols.http";

    /// <summary>
    /// 操作说明末尾的权限要求
    /// </summary>
    /// <remarks>
    /// 参数：<c>permission</c>（权限码）、<c>name</c>（权限的显示名）
    /// </remarks>
    public const string OpenApiPermissionRequired = "protocols.http.openapi_permission_required";

    /// <summary>
    /// 操作说明末尾的权限要求（权限没有显示名）
    /// </summary>
    /// <remarks>
    /// 参数：<c>permission</c>
    /// </remarks>
    public const string OpenApiPermissionCodeRequired = "protocols.http.openapi_permission_code_required";

    /// <summary>
    /// 操作说明末尾的策略要求
    /// </summary>
    /// <remarks>
    /// 参数：<c>policy</c>
    /// </remarks>
    public const string OpenApiPolicyRequired = "protocols.http.openapi_policy_required";

    /// <summary>
    /// 操作说明末尾的登录要求
    /// </summary>
    public const string OpenApiAuthenticationRequired = "protocols.http.openapi_authentication_required";

    /// <summary>
    /// 操作说明末尾的二次验证要求
    /// </summary>
    /// <remarks>
    /// 参数：<c>maxAge</c>（秒）
    /// </remarks>
    public const string OpenApiStepUpRequired = "protocols.http.openapi_step_up_required";

    /// <summary>
    /// 成功响应的说明
    /// </summary>
    public const string OpenApiSuccess = "protocols.http.openapi_success";

    /// <summary>
    /// 失败响应的说明
    /// </summary>
    public const string OpenApiError = "protocols.http.openapi_error";

    /// <summary>
    /// <c>x-tagGroups</c> 里没进任何组的标签所在组的名字
    /// </summary>
    public const string OpenApiUngrouped = "protocols.http.openapi_ungrouped";

    /// <summary>
    /// 操作的请求体超过上限
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>（操作 ID）、<c>max</c>（上限字节数）
    /// </remarks>
    public const string RequestBodyTooLarge = "protocols.http.request_body_too_large";

    /// <summary>
    /// 操作的请求体不是 JSON
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>（操作 ID）、<c>type</c>（收到的 <c>Content-Type</c>，没有时为空）
    /// </remarks>
    public const string RequestBodyNotJson = "protocols.http.request_body_not_json";

    /// <summary>
    /// 两个操作推导出同一条路由
    /// </summary>
    /// <remarks>
    /// 映射之后登记的一组被拒时的文案（ADR-0251）。参数：<c>existing</c>（已占用这条路由的操作 ID）、<c>id</c>（新增的操作 ID）、<c>route</c>（方法与模板）
    /// </remarks>
    public const string RouteDuplicate = "protocols.http.route_duplicate";

    /// <summary>
    /// 本包的消息目录
    /// </summary>
    public static MessageCatalog Catalog => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(HttpMessages));
}
