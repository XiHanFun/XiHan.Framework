// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace XiHan.Framework.Cli.Packaging;

/// <summary>
/// 找出配置文件里带值的凭据键
/// </summary>
/// <remarks>
/// 生成 ConfigMap 之前核对：ConfigMap 不加密、读得到它的人多（ADR-0222）。凭据名按 RFC-0014「选项里的凭据」，外加 <c>ConnectionStrings</c> 节；值为空或 <c>null</c> 的是占位，不算。只看 JSON，解析不了的文件不判定
/// </remarks>
internal static partial class ConfigSecretScanner
{
    /// <summary>
    /// 找出一份 JSON 配置里带值的凭据键
    /// </summary>
    /// <remarks>
    /// 返回配置路径（以 <c>:</c> 连接，数组按下标），按出现顺序，不带值
    /// </remarks>
    /// <param name="json">配置文件的全文</param>
    /// <returns>带值的凭据键的配置路径；没有或不是 JSON 时为空集合</returns>
    public static IReadOnlyList<string> Scan(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException)
        {
            // 不是 JSON 的配置文件认不出键名，不扫描
            return [];
        }

        using (document)
        {
            var found = new List<string>();
            Walk(document.RootElement, string.Empty, found);
            return found;
        }
    }

    /// <summary>
    /// 深度优先走一遍
    /// </summary>
    /// <param name="element">当前的 JSON 值</param>
    /// <param name="path">当前值的配置路径，根为空字符串</param>
    /// <param name="found">已找到的凭据键，结果追加在这里</param>
    private static void Walk(JsonElement element, string path, List<string> found)
    {
        // 对象按键名判断，数组按下标往里找，标量自己没有键名不用看
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                // 键名像凭据的不再往里走，其余的继续深入
                foreach (var property in element.EnumerateObject())
                {
                    var child = path.Length == 0 ? property.Name : path + ":" + property.Name;
                    // 凭据键下面的整棵子树都算凭据（ConnectionStrings 节下的每个连接串）；只要有一个非空值就报这个键
                    if (CredentialName().IsMatch(property.Name))
                    {
                        // 值全是空的只是占位，留给部署时填写，不算泄露
                        if (HasValue(property.Value))
                        {
                            found.Add(child);
                        }

                        continue;
                    }

                    Walk(property.Value, child, found);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                // 数组元素用序号作键，与 .NET 配置的键写法一致
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, path + ":" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), found);
                    index++;
                }

                break;
        }
    }

    /// <summary>
    /// 是否有非空的值
    /// </summary>
    /// <remarks>
    /// 空串与 <c>null</c> 是占位；数字、布尔照常算值
    /// </remarks>
    /// <param name="element">凭据键的值</param>
    /// <returns>自身或子树里有任何一个非空值时为真</returns>
    private static bool HasValue(JsonElement element) => element.ValueKind switch
    {
        // 对象与数组往里找，有一处非空就算有值
        JsonValueKind.String => element.GetString() is { Length: > 0 },
        JsonValueKind.Object => element.EnumerateObject().Any(static property => HasValue(property.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(HasValue),
        JsonValueKind.Null or JsonValueKind.Undefined => false,
        _ => true,
    };

    /// <summary>
    /// 凭据名的匹配
    /// </summary>
    /// <remarks>
    /// 配置键不区分大小写；规则同 RFC-0014「选项里的凭据」，外加 <c>ConnectionStrings</c>
    /// </remarks>
    /// <returns>源生成的正则</returns>
    [GeneratedRegex("(Password|Passphrase|Secret|SecretKey|AccessKey|AccessKeyId|ApiKey|PrivateKey|ConnectionStrings?|Credentials?)\\z|^(Access|Refresh|Bearer|Session)?Token\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CredentialName();
}
