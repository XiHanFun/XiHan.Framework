// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Localization.Abstractions.Messages;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Hosting.CommandLine;

/// <summary>
/// 命令行宿主的消息键
/// </summary>
/// <remarks>
/// 用法、命令说明与用法错误；各语言文案在本包的 <c>Localization/&lt;区域&gt;.json</c>，<c>AddXiHanCommandLine()</c> 注册 <see cref="Catalog"/>
/// </remarks>
[ApiLevel(Stability.Preview, "5.0")]
public static class CommandLineMessages
{
    /// <summary>
    /// 目录名
    /// </summary>
    public const string CatalogName = "hosting.commandline";

    /// <summary>
    /// 用法行
    /// </summary>
    /// <remarks>
    /// 参数：<c>program</c>
    /// </remarks>
    public const string Usage = "hosting.commandline.usage";

    /// <summary>
    /// 命令列表的标题
    /// </summary>
    public const string Commands = "hosting.commandline.commands";

    /// <summary>
    /// <c>&lt;resource&gt; &lt;verb&gt;</c> 简写的说明
    /// </summary>
    public const string OperationShorthand = "hosting.commandline.operation_shorthand";

    /// <summary>
    /// 命令不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>command</c>
    /// </remarks>
    public const string CommandUnknown = "hosting.commandline.command_unknown";

    /// <summary>
    /// <c>help</c> 命令的说明
    /// </summary>
    public const string HelpDescription = "hosting.commandline.help_description";

    /// <summary>
    /// <c>graph</c> 命令的说明
    /// </summary>
    public const string GraphDescription = "hosting.commandline.graph_description";

    /// <summary>
    /// <c>pipeline</c> 命令的说明
    /// </summary>
    public const string PipelineDescription = "hosting.commandline.pipeline_description";

    /// <summary>
    /// <c>operations</c> 命令的说明
    /// </summary>
    public const string OperationsDescription = "hosting.commandline.operations_description";

    /// <summary>
    /// <c>invoke</c> 命令的说明
    /// </summary>
    public const string InvokeDescription = "hosting.commandline.invoke_description";

    /// <summary>
    /// <c>invoke</c> 缺少操作 ID
    /// </summary>
    public const string InvokeOperationMissing = "hosting.commandline.invoke_operation_missing";

    /// <summary>
    /// <c>--json</c> 不是 JSON 对象
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>
    /// </remarks>
    public const string InvokeJsonInvalid = "hosting.commandline.invoke_json_invalid";

    /// <summary>
    /// 字段选项写不成 JSON 载荷
    /// </summary>
    /// <remarks>
    /// 参数：<c>reason</c>（英文的固定文本：名字或值有孤立的代理项，ADR-0318）；与 <see cref="InvokeJsonInvalid"/> 同一个错误码与退出码
    /// </remarks>
    public const string InvokeFieldInvalid = "hosting.commandline.invoke_field_invalid";

    /// <summary>
    /// <c>--data</c> 指向的文件不存在
    /// </summary>
    /// <remarks>
    /// 参数：<c>path</c>
    /// </remarks>
    public const string InvokeDataMissing = "hosting.commandline.invoke_data_missing";

    /// <summary>
    /// <c>--timeout</c> 不是正数秒
    /// </summary>
    public const string InvokeTimeoutInvalid = "hosting.commandline.invoke_timeout_invalid";

    /// <summary>
    /// <c>--authorization</c> 格式不对
    /// </summary>
    public const string InvokeAuthorizationInvalid = "hosting.commandline.invoke_authorization_invalid";

    /// <summary>
    /// 操作未登记或未暴露给命令行
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>
    /// </remarks>
    public const string OperationNotExposed = "hosting.commandline.operation_not_exposed";

    /// <summary>
    /// 被调用的操作已弃用
    /// </summary>
    /// <remarks>
    /// 参数：<c>id</c>。<c>invoke</c> 调到稳定性为 <see cref="Stability.Deprecated"/> 的操作时写到 stderr，带 <c>--help</c> 的命令行指向这样的操作时写在帮助之后（ADR-0280）
    /// </remarks>
    public const string OperationDeprecated = "hosting.commandline.operation_deprecated";

    /// <summary>
    /// 本包的消息目录
    /// </summary>
    public static MessageCatalog Catalog => MessageCatalog.FromEmbeddedResources(CatalogName, typeof(CommandLineMessages));
}
