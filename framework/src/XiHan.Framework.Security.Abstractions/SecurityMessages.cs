// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Security.Abstractions;

/// <summary>
/// 安全子系统的消息键
/// </summary>
/// <remarks>
/// 各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，Provider 装配时注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Stable, "5.0")]
public static class SecurityMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "security";

    /// <summary>
    /// 调用需要认证
    /// </summary>
    public const string AuthenticationRequired = "security.authentication.required";

    /// <summary>
    /// 认证方案不受支持
    /// </summary>
    /// <remarks>
    /// 参数：<c>scheme</c>
    /// </remarks>
    public const string UnsupportedScheme = "security.authentication.unsupported_scheme";

    /// <summary>
    /// 策略不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>policy</c>
    /// </remarks>
    public const string PolicyNotFound = "security.policy.not_found";

    /// <summary>
    /// 操作契约引用的策略不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>、<c>owner</c>、<c>policy</c>。授权能力启动之后登记的操作（插件握手之后）在登记时返回
    /// </remarks>
    public const string OperationPolicyUnregistered = "security.policy.operation_unregistered";

    /// <summary>
    /// 缺少权限
    /// </summary>
    /// <remarks>
    /// 参数：<c>permission</c>
    /// </remarks>
    public const string PermissionMissing = "security.permission.missing";

    /// <summary>
    /// 需要二次验证
    /// </summary>
    /// <remarks>
    /// 参数：<c>maxAge</c>（秒）
    /// </remarks>
    public const string StepUpRequired = "security.step_up.required";

    /// <summary>
    /// 代为操作的身份不能执行要求二次验证的操作
    /// </summary>
    public const string StepUpDelegated = "security.step_up.delegated";

    /// <summary>
    /// 要撤销的权限授予不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>subject</c>、<c>permission</c>、<c>tenant</c>（每个租户的授予为 <c>*</c>）；平台授予用 <see cref="PlatformGrantNotFound"/>
    /// </remarks>
    public const string GrantNotFound = "security.grant.not_found";

    /// <summary>
    /// 要撤销的平台授予不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>subject</c>、<c>permission</c>（ADR-0197）
    /// </remarks>
    public const string PlatformGrantNotFound = "security.grant.platform_not_found";

    /// <summary>
    /// 授予列表的分页越界
    /// </summary>
    /// <remarks>
    /// 参数：<c>skip</c>、<c>take</c>、<c>max</c>。与 <see cref="SecurityErrors.GrantQueryInvalid"/> 搭配
    /// </remarks>
    public const string GrantQueryPageInvalid = "security.grant.query_page_invalid";

    /// <summary>
    /// API Key 无效
    /// </summary>
    public const string InvalidApiKey = "security.api_key.invalid";

    /// <summary>
    /// 授予存储容量已满
    /// </summary>
    /// <remarks>
    /// 参数：<c>capacity</c>
    /// </remarks>
    public const string GrantStoreCapacityExceeded = "security.grant_store.capacity_exceeded";

    /// <summary>
    /// 授予存储不可达
    /// </summary>
    /// <remarks>
    /// 错误码 <see cref="SecurityErrors.StoreUnavailable"/>；不带参数：底层原因（连接、超时、事务失败）只进日志与内部错误，不对调用方暴露
    /// </remarks>
    public const string GrantStoreUnavailable = "security.grant_store.unavailable";

    /// <summary>
    /// 主体存储容量已满
    /// </summary>
    /// <remarks>
    /// 参数：<c>capacity</c>
    /// </remarks>
    public const string PrincipalStoreCapacityExceeded = "security.principal_store.capacity_exceeded";

    /// <summary>
    /// 令牌无效、过期或签名不符
    /// </summary>
    public const string InvalidToken = "security.token.invalid";

    /// <summary>
    /// 令牌缺少主体声明
    /// </summary>
    /// <remarks>
    /// 参数：<c>claim</c>
    /// </remarks>
    public const string TokenSubjectMissing = "security.token.subject_missing";

    /// <summary>
    /// 签发者的元数据不可达
    /// </summary>
    /// <remarks>
    /// 参数：<c>authority</c>
    /// </remarks>
    public const string IssuerUnavailable = "security.issuer.unavailable";

    /// <summary>
    /// 条件运算符不受支持
    /// </summary>
    /// <remarks>
    /// 参数：<c>operator</c>（整数值）
    /// </remarks>
    public const string ConditionOperatorUnsupported = "security.condition.operator_unsupported";

    /// <summary>
    /// 条件属性名为空
    /// </summary>
    public const string ConditionAttributeRequired = "security.condition.attribute_required";

    /// <summary>
    /// 条件属性未登记
    /// </summary>
    /// <remarks>
    /// 参数：<c>attribute</c>
    /// </remarks>
    public const string ConditionAttributeUnknown = "security.condition.attribute_unknown";

    /// <summary>
    /// 运算符不能用于该值种类的属性
    /// </summary>
    /// <remarks>
    /// 参数：<c>operator</c>、<c>kind</c>、<c>attribute</c>
    /// </remarks>
    public const string ConditionOperatorMismatch = "security.condition.operator_mismatch";

    /// <summary>
    /// 运算符不能用于该值种类的多值属性
    /// </summary>
    /// <remarks>
    /// 参数：<c>operator</c>、<c>kind</c>、<c>attribute</c>
    /// </remarks>
    public const string ConditionOperatorMismatchMultiValued = "security.condition.operator_mismatch_multi_valued";

    /// <summary>
    /// 条件值为空
    /// </summary>
    public const string ConditionValueRequired = "security.condition.value_required";

    /// <summary>
    /// 条件值不是合法的值种类
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>、<c>value</c>
    /// </remarks>
    public const string ConditionValueInvalid = "security.condition.value_invalid";

    /// <summary>
    /// 集合为空
    /// </summary>
    public const string ConditionListEmpty = "security.condition.list_empty";

    /// <summary>
    /// 集合元素不是合法的值种类
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>、<c>element</c>
    /// </remarks>
    public const string ConditionListElementInvalid = "security.condition.list_element_invalid";

    /// <summary>
    /// JSON 数组里的集合元素不是字符串、数字或布尔
    /// </summary>
    /// <remarks>
    /// 参数：<c>element</c>
    /// </remarks>
    public const string ConditionListElementUnsupported = "security.condition.list_element_unsupported";

    /// <summary>
    /// 集合不是合法的 JSON 数组
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string ConditionListJsonInvalid = "security.condition.list_json_invalid";

    /// <summary>
    /// 区间对象缺 <c>min</c> 或 <c>max</c>
    /// </summary>
    public const string ConditionRangeObjectInvalid = "security.condition.range_object_invalid";

    /// <summary>
    /// 区间不是正好两个值
    /// </summary>
    public const string ConditionRangeArity = "security.condition.range_arity";

    /// <summary>
    /// 区间的值不是合法的值种类
    /// </summary>
    /// <remarks>
    /// 参数：<c>kind</c>、<c>value</c>
    /// </remarks>
    public const string ConditionRangeValueInvalid = "security.condition.range_value_invalid";

    /// <summary>
    /// 区间下限大于上限
    /// </summary>
    /// <remarks>
    /// 参数：<c>value</c>
    /// </remarks>
    public const string ConditionRangeReversed = "security.condition.range_reversed";

    /// <summary>
    /// 取不到条件属性的值
    /// </summary>
    /// <remarks>
    /// 参数：<c>attribute</c>
    /// </remarks>
    public const string ConditionAttributeMissing = "security.condition.attribute_missing";

    /// <summary>
    /// 条件属性暂不可得
    /// </summary>
    /// <remarks>
    /// 参数：<c>attribute</c>
    /// </remarks>
    public const string ConditionAttributePending = "security.condition.attribute_pending";

    /// <summary>
    /// 条件属性的值不是登记的值种类
    /// </summary>
    /// <remarks>
    /// 参数：<c>attribute</c>、<c>kind</c>、<c>value</c>
    /// </remarks>
    public const string ConditionAttributeInvalid = "security.condition.attribute_invalid";

    /// <summary>
    /// WebAuthn 响应核对不通过
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string WebAuthnVerificationFailed = "security.webauthn.verification_failed";

    /// <summary>
    /// WebAuthn 签名计数没有增加
    /// </summary>
    /// <remarks>
    /// 参数：<c>stored</c>、<c>received</c>
    /// </remarks>
    public const string WebAuthnCounterRegressed = "security.webauthn.counter_regressed";

    /// <summary>
    /// WebAuthn 响应解析不了
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string WebAuthnResponseMalformed = "security.webauthn.response_malformed";

    /// <summary>
    /// WebAuthn 公钥的算法不支持
    /// </summary>
    /// <remarks>
    /// 参数：<c>algorithm</c>
    /// </remarks>
    public const string WebAuthnAlgorithmUnsupported = "security.webauthn.algorithm_unsupported";

    /// <summary>
    /// 延迟装载的目录
    /// </summary>
    /// <remarks>
    /// 首次访问时读嵌入的语言文件，之后复用同一实例
    /// </remarks>
    private static readonly Lazy<MessageCatalog> _catalog = new(static () => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(SecurityMessages)));

    /// <summary>
    /// 目录实例
    /// </summary>
    /// <remarks>
    /// 首次访问时从嵌入资源装载
    /// </remarks>
    public static MessageCatalog Catalog => _catalog.Value;
}
