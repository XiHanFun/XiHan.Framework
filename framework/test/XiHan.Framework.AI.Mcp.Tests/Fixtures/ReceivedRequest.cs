// Copyright (c) XiHanFun Contributors. Licensed under the MIT License.
// See the LICENSE file in the project root for full license text.

using System.Text.Json.Nodes;

namespace XiHan.Framework.AI.Mcp.Tests.Fixtures;

/// <summary>
/// 仿真服务收到的一个请求
/// </summary>
/// <param name="Method">HTTP 方法</param>
/// <param name="Address">地址</param>
/// <param name="Headers">请求头</param>
/// <param name="Rpc">JSON-RPC 的方法名；没有正文为空</param>
/// <param name="Body">正文；没有为空</param>
internal sealed record ReceivedRequest(string Method, Uri Address, IReadOnlyDictionary<string, string> Headers, string? Rpc, JsonNode? Body);
