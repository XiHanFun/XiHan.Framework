// Copyright (c) 2021-Present XiHanFun and contributors.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using XiHan.Framework.Messaging.Abstractions;
using XiHan.Framework.Messaging.Abstractions.Envelopes;
using XiHan.Framework.Messaging.Abstractions.Publishing;
using XiHan.Framework.Plugins.Protocol.V1;
using XiHan.Framework.Primitives;
using Error = XiHan.Framework.Primitives.Error;
using ProtoStatus = XiHan.Framework.Plugins.Protocol.V1.Status;

namespace XiHan.Framework.Plugins.Protocol.Mapping;

/// <summary>
/// <c>Host.Publish</c> 的批量分组
/// </summary>
/// <remarks>
/// 两种宿主共用。逐项校验主题与信封，不合法的直接写结果；通过的按主题分组（保持首次出现的主题顺序与组内顺序），宿主对每组调用一次 <see cref="IMessagePublisher.PublishManyAsync(string, IReadOnlyList{MessageEnvelope}, CancellationToken)"/> 后把逐项结果回填到原始位置
/// </remarks>
internal static class PluginPublishBatches
{
    /// <summary>
    /// 分组
    /// </summary>
    /// <remarks>
    /// <paramref name="unavailable"/> 非空表示宿主没有消息发布器：每一项都写该错误，不分组
    /// </remarks>
    /// <param name="envelopes">请求的信封</param>
    /// <param name="statuses">与信封等长的结果数组；校验失败的位置在此写入</param>
    /// <param name="unavailable">宿主没有消息发布器时的错误</param>
    /// <param name="admit">逐项准入：返回错误的那一项写该错误、不发布（如信封自报的租户越界，ADR-0195）</param>
    /// <returns>每个主题一组：主题、各项在请求里的位置与消息；按主题首次出现的先后</returns>
    public static IReadOnlyList<(string Topic, IReadOnlyList<int> Indexes, IReadOnlyList<MessageEnvelope> Messages)> Collect(IReadOnlyList<Envelope> envelopes, ProtoStatus[] statuses, Error? unavailable, Func<Envelope, Error?> admit)
    {
        ArgumentNullException.ThrowIfNull(envelopes);
        ArgumentNullException.ThrowIfNull(statuses);
        ArgumentNullException.ThrowIfNull(admit);
        var groups = new Dictionary<string, (List<int> Indexes, List<MessageEnvelope> Messages)>(StringComparer.Ordinal);
        var topics = new List<string>();
        // 逐项核对：没通过的当场写结果，通过的归到它的主题组
        for (var index = 0; index < envelopes.Count; index++)
        {
            var envelope = envelopes[index];
            // 宿主不能发布：每一项都是这个错误
            if (unavailable is not null)
            {
                statuses[index] = PluginErrorMapper.ToStatus(unavailable);
                continue;
            }

            // 主题不合文法
            if (!TopicName.IsValid(envelope.Topic))
            {
                statuses[index] = PluginErrorMapper.ToStatus(Error.Validation(MessagingErrors.InvalidTopic, MessagingMessages.InvalidTopic, MessageArguments.Of(("topic", envelope.Topic))));
                continue;
            }

            // 准入没过：只拒这一项，其余照常
            if (admit(envelope) is { } denied)
            {
                statuses[index] = PluginErrorMapper.ToStatus(denied);
                continue;
            }

            var converted = PluginEnvelopeMapper.FromProto(envelope);
            // 信封的属性不合法
            if (!converted.TryGetValue(out var message))
            {
                statuses[index] = PluginErrorMapper.ToStatus(converted.Error!);
                continue;
            }

            // 第一次遇到这个主题：新建一组，并记下主题的先后
            if (!groups.TryGetValue(envelope.Topic, out var group))
            {
                group = ([], []);
                groups[envelope.Topic] = group;
                topics.Add(envelope.Topic);
            }

            group.Indexes.Add(index);
            group.Messages.Add(message);
        }

        var batches = new List<(string, IReadOnlyList<int>, IReadOnlyList<MessageEnvelope>)>(topics.Count);
        // 按主题出现的先后输出，组内保持请求里的次序
        foreach (var topic in topics)
        {
            var (indexes, messages) = groups[topic];
            batches.Add((topic, indexes, messages));
        }

        return batches;
    }

    /// <summary>
    /// 把一组的逐项结果回填到原始位置
    /// </summary>
    /// <param name="statuses">与请求的信封等长的结果数组</param>
    /// <param name="indexes">这一组各项在请求里的位置</param>
    /// <param name="results">发布器给出的逐项结果，与 <paramref name="indexes"/> 一一对应</param>
    public static void Scatter(ProtoStatus[] statuses, IReadOnlyList<int> indexes, IReadOnlyList<Result> results)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        ArgumentNullException.ThrowIfNull(indexes);
        ArgumentNullException.ThrowIfNull(results);
        // 数目对不上：无法判断哪个结果属于哪一项
        if (results.Count != indexes.Count)
        {
            throw new InvalidOperationException($"The publisher returned {results.Count} results for {indexes.Count} envelopes.");
        }

        for (var position = 0; position < indexes.Count; position++)
        {
            statuses[indexes[position]] = PluginErrorMapper.ToStatus(results[position]);
        }
    }
}
