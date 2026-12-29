// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using XiHan.Framework.Cli.Knowledge;
using XiHan.Framework.Primitives;

namespace XiHan.Framework.Cli.Integration;

/// <summary>
/// 把 MCP 服务配置与使用技能写进项目
/// </summary>
/// <remarks>
/// <see cref="Plan"/> 只算动作、不碰磁盘；<see cref="Apply"/> 写入，JSON 配置只改本服务一项，其余内容原样保留；<see cref="Check"/> 核对是否已经生效
/// </remarks>
internal static class SetupPlanner
{
    /// <summary>
    /// 支持的编码助手
    /// </summary>
    public static readonly IReadOnlyList<string> Clients = ["claude", "cursor", "vscode", "codex"];

    /// <summary>
    /// 支持的模式：只写 MCP、只写技能、两者都写
    /// </summary>
    public static readonly IReadOnlyList<string> Modes = ["mcp", "skill", "both"];

    /// <summary>
    /// 读配置文件用的严格 UTF-8 编码
    /// </summary>
    /// <remarks>
    /// 遇到非法的字节序列抛出，不悄悄换成 U+FFFD：换了的话合并之后写回去，用户文件里的那几个字节就被改掉了（ADR-0312）
    /// </remarks>
    private static readonly UTF8Encoding _strictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 写 JSON 配置的选项：缩进、LF 换行、不转义中文与引号外的字符
    /// </summary>
    private static readonly JsonWriterOptions _writerOptions = new() { Indented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// 启动服务端的命令
    /// </summary>
    /// <remarks>
    /// 经 <c>dnx</c> 按版本运行本工具的 <c>mcp</c> 命令；Windows 上的 Claude Code 不经 shell 启动子进程，要经 <c>cmd /c</c> 才找得到 <c>dnx</c>
    /// </remarks>
    /// <param name="client">编码助手的名字</param>
    /// <param name="version">服务端钉住的工具版本</param>
    /// <param name="windows">是否在 Windows 上</param>
    /// <returns>可执行文件名与它的参数</returns>
    public static (string Command, IReadOnlyList<string> Arguments) ServerCommand(string client, string version, bool windows)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(version);
        string[] arguments = ["XiHan.Framework.Cli@" + version, "--yes", "--", "mcp"];
        return client == "claude" && windows ? ("cmd", ["/c", "dnx", .. arguments]) : ("dnx", arguments);
    }

    /// <summary>
    /// 按编码助手与模式算出要做的事
    /// </summary>
    /// <param name="client">编码助手，见 <see cref="Clients"/></param>
    /// <param name="mode">模式，见 <see cref="Modes"/></param>
    /// <param name="root">项目根目录</param>
    /// <param name="version">服务端钉住的工具版本</param>
    /// <param name="windows">是否在 Windows 上</param>
    /// <param name="skill">使用技能的原文</param>
    /// <returns>按执行顺序排列的动作，此时还没有写盘</returns>
    public static IReadOnlyList<SetupAction> Plan(string client, string mode, string root, string version, bool windows, string skill)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(mode);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(skill);
        var actions = new List<SetupAction>();
        var (command, arguments) = ServerCommand(client, version, windows);
        // 要配置 MCP 服务：各编码助手的文件位置与格式不同
        if (mode != "skill")
        {
            actions.Add(client switch
            {
                "claude" => new SetupAction(SetupActionKind.Json, Path.Combine(root, ".mcp.json"), "mcpServers", Entry(command, arguments, typed: false)),
                "cursor" => new SetupAction(SetupActionKind.Json, Path.Combine(root, ".cursor", "mcp.json"), "mcpServers", Entry(command, arguments, typed: false)),
                // VS Code 的服务表键是 servers，每一项要写传输类型
                "vscode" => new SetupAction(SetupActionKind.Json, Path.Combine(root, ".vscode", "mcp.json"), "servers", Entry(command, arguments, typed: true)),
                // Codex 只有用户级配置 ~/.codex/config.toml，不替用户改家目录里的文件，只给出片段
                _ => new SetupAction(SetupActionKind.Print, "~/.codex/config.toml", Content: string.Join('\n',
                    "[mcp_servers." + KnowledgeFeature.ServerName + "]",
                    "command = \"" + command + "\"",
                    "args = [" + string.Join(", ", arguments.Select(static a => "\"" + a + "\"")) + "]")),
            });
        }

        // 要写使用技能：Claude Code 读 .claude/skills，其余读 .agents/skills
        if (mode != "mcp")
        {
            var directory = client == "claude" ? Path.Combine(".claude", "skills") : Path.Combine(".agents", "skills");
            actions.Add(new SetupAction(SetupActionKind.File, Path.Combine(root, directory, KnowledgeFeature.ServerName, "SKILL.md"), Content: skill));
        }

        return actions;
    }

    /// <summary>
    /// 动作对应的片段
    /// </summary>
    /// <remarks>
    /// JSON 动作是 <c>{ 服务表: { 服务名: 配置 } }</c>，其余是要写入或打印的文本
    /// </remarks>
    /// <param name="action">要给出片段的动作</param>
    /// <returns>片段文本；没有内容时为空字符串</returns>
    public static string Snippet(SetupAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return action.Kind == SetupActionKind.Json
            ? Serialize(new JsonObject { [action.Key!] = new JsonObject { [KnowledgeFeature.ServerName] = action.Entry!.DeepClone() } })
            : action.Content ?? string.Empty;
    }

    /// <summary>
    /// 读一份 JSON 配置
    /// </summary>
    /// <remarks>
    /// 文件不存在或为空时是空对象；不是合法 JSON 对象（含注释的 JSONC 与不是合法 UTF-8 的文件也算）时返回 <see cref="CliErrors.SetupConfigInvalid"/>，文件不动，由用户按 <c>--dry-run</c> 打印的片段手工合并
    /// </remarks>
    /// <param name="path">配置文件路径</param>
    /// <returns>配置对象；不能合并时为失败</returns>
    public static Result<JsonObject> ReadConfig(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        // 还没有配置：从空对象开始合并
        if (!File.Exists(path))
        {
            return new JsonObject();
        }

        // 与 File.ReadAllText 一样按字节顺序标记识别编码（UTF-8 的 BOM 跳过），只是 UTF-8 的非法字节序列不换成 U+FFFD
        string text;
        try
        {
            using var reader = new StreamReader(path, _strictUtf8, detectEncodingFromByteOrderMarks: true);
            text = reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            // 文件不是合法的 UTF-8：改写会损坏原内容，交给用户处理
            return Error.Validation(CliErrors.SetupConfigInvalid, CliMessages.SetupConfigInvalid, MessageArguments.Of(("path", path), ("reason", "the file is not valid UTF-8")));
        }

        // 空文件同样从空对象开始
        if (string.IsNullOrWhiteSpace(text))
        {
            return new JsonObject();
        }

        try
        {
            // 顶层必须是对象，数组等其他形状没有地方放服务表
            return JsonNode.Parse(text) is JsonObject config
                ? config
                : Error.Validation(CliErrors.SetupConfigInvalid, CliMessages.SetupConfigNotObject, MessageArguments.Of(("path", path)));
        }
        catch (JsonException exception)
        {
            // 不是合法 JSON，或带了注释、尾随逗号：失败文案带上解析器给的原因
            return Error.Validation(CliErrors.SetupConfigInvalid, CliMessages.SetupConfigInvalid, MessageArguments.Of(("path", path), ("reason", exception.Message)));
        }
    }

    /// <summary>
    /// 执行一条动作
    /// </summary>
    /// <remarks>
    /// JSON 配置只替换服务表里本服务的一项，别的服务与别的顶层键原样保留；只打印的动作什么都不写
    /// </remarks>
    /// <param name="action">要执行的动作</param>
    /// <returns>成功，或配置文件不能合并时的失败</returns>
    public static Result Apply(SetupAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        // 只打印的动作由用户自己放进配置，这里什么都不做
        if (action.Kind == SetupActionKind.Print)
        {
            return Result.Success();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(action.Path)!);
        // 使用技能整份覆盖写入
        if (action.Kind == SetupActionKind.File)
        {
            File.WriteAllText(action.Path, action.Content, new UTF8Encoding(false));
            return Result.Success();
        }

        // JSON 配置先读出原内容，再合并进去
        var read = ReadConfig(action.Path);
        // 读不通：返回失败，原文件不动
        if (!read.TryGetValue(out var config))
        {
            return read.Error!;
        }

        // 还没有服务表，或它不是对象：换成一张新的空表
        if (config[action.Key!] is not JsonObject servers)
        {
            servers = [];
            config[action.Key!] = servers;
        }

        // 只写本服务这一项，其余服务原样保留
        servers[KnowledgeFeature.ServerName] = action.Entry!.DeepClone();
        File.WriteAllText(action.Path, Serialize(config) + "\n", new UTF8Encoding(false));
        return Result.Success();
    }

    /// <summary>
    /// 核对一条动作是否已经生效
    /// </summary>
    /// <param name="action">要核对的动作</param>
    /// <returns>未生效的说明；已生效或只打印的动作为空</returns>
    public static string? Check(SetupAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        // 只打印的动作没有落到项目里，无从核对
        if (action.Kind == SetupActionKind.Print)
        {
            return null;
        }

        // 该有的文件还不存在
        if (!File.Exists(action.Path))
        {
            return CliMessages.SetupMissingFile.L(("path", action.Path));
        }

        // 使用技能按全文比较，升级工具后内容不同即视为未生效
        if (action.Kind == SetupActionKind.File)
        {
            return File.ReadAllText(action.Path) == action.Content ? null : CliMessages.SetupSkillDiffers.L(("path", action.Path));
        }

        var read = ReadConfig(action.Path);
        // 配置读不通：把原因当作未生效的说明
        if (!read.TryGetValue(out var config))
        {
            return read.Error!.Message;
        }

        var current = config[action.Key!]?[KnowledgeFeature.ServerName];
        // 配置里没有本服务这一项
        if (current is null)
        {
            return CliMessages.SetupMissingEntry.L(("path", action.Path), ("server", KnowledgeFeature.ServerName));
        }

        // 按 JSON 的值比较，键的先后与缩进不同不算差异
        return JsonNode.DeepEquals(current, action.Entry) ? null : CliMessages.SetupEntryDiffers.L(("path", action.Path), ("server", KnowledgeFeature.ServerName));
    }

    /// <summary>
    /// 一项 stdio 服务配置
    /// </summary>
    /// <param name="command">可执行文件名</param>
    /// <param name="arguments">命令的参数</param>
    /// <param name="typed">是否写出传输类型，VS Code 需要</param>
    /// <returns>服务配置对象</returns>
    private static JsonObject Entry(string command, IReadOnlyList<string> arguments, bool typed)
    {
        var entry = new JsonObject();
        // VS Code 要求每一项写明传输类型
        if (typed)
        {
            entry["type"] = "stdio";
        }

        entry["command"] = command;
        entry["args"] = new JsonArray([.. arguments.Select(static a => (JsonNode?)JsonValue.Create(a))]);
        return entry;
    }

    /// <summary>
    /// 缩进写出一个 JSON 节点
    /// </summary>
    /// <param name="node">要写出的节点</param>
    /// <returns>缩进后的 JSON 文本，末尾没有换行</returns>
    private static string Serialize(JsonNode node)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, _writerOptions))
        {
            node.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
