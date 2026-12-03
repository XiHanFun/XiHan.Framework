# ADR-0379 CloudEvents 出站超时返回不可达而不抛出

## 状态

已采纳。改动范围：
- `Protocols.CloudEvents`：`CloudEventsWebhookPublisher` 发送请求处多捕获一类异常；`LoggerMessage` 模板与 `CloudEventsErrors.WebhookUnreachable` 的 XML 文档随之修改。
- 文档：`protocols/cloudevents.md`、`packages/protocols-cloudevents.md`。

复用已登记的 `PROTOCOLS_UNAVAILABLE_002` 与消息键 `protocols.cloudevents.webhook_unreachable`，错误详情的键不变，公开签名不变，`PublicAPI` 文件不动。

## 日期

2026-12-03

## 背景

`CloudEventsWebhookPublisher` 实现 `IMessagePublisher`，契约是可恢复的失败返回 `Result` / `Error`。接收方不作答、命名客户端的 `HttpClient.Timeout` 到期时，`PublishAsync` 与 `PublishManyAsync` 却抛出 `TaskCanceledException`。调用方要么自己捕获，要么让消息处理器按处理器异常处理；从异常类型看不出是超时还是自己取消了。文档把这写成了现状限制，建议「想让超时也走 `Result`，在处理器里捕获它」。

## 查明的事实

- **原来的捕获**：`SendAsync` 只捕获 `HttpRequestException`，翻译成 `PROTOCOLS_UNAVAILABLE_002`，`reason` 写异常类型全名、完整异常记 Warning（ADR-0115）。
- **超时的形态**：`HttpClient` 的超时抛 `TaskCanceledException`，`InnerException` 是 `TimeoutException`，传入的令牌没有取消。调用方取消时，传入的令牌已经取消。处理器（`DelegatingHandler`）自己取消请求时，抛出的取消异常同样不对应调用方的令牌。
- **先例**：`KubernetesLeaseClient`、`NacosConfigurationClient`、`DataSourceRegistry` 都用「调用方令牌没有取消」来区分超时与取消，后两处捕获的是 `OperationCanceledException`。
- **错误码**：规范 `conventions/error-codes.md` 把 `PROTOCOLS_UNAVAILABLE_002` 登记为「Webhook 无法连接」。超时是对方没有在期限内作答，与连不上同属「对方不可达」，调用方的处理（推后重试）相同，不需要新码。
- **复现**：`WebhookTimeoutTests.HttpClientTimeout_IsReturnedAsUnreachable_ForSingleAndBatchPublishes` 在改动前失败，`TaskCanceledException` 从发布者冒出。`CallerCancellation_IsThrown_AndNotLogged` 改动前后都通过，守住调用方取消的语义。

## 备选

1. **调用方令牌没有取消时，把 `OperationCanceledException` 当作不可达**：采纳。覆盖 `HttpClient.Timeout` 与处理器自己的取消，判断条件与仓库里其余的出站客户端一致。
2. **只捕获 `TaskCanceledException`**：否决。处理器自己用 `CancellationTokenSource` 放弃请求时可能抛普通的 `OperationCanceledException`，同样不是调用方的取消，漏掉它会留下同一个缺口。
3. **只看 `InnerException is TimeoutException`**：否决。这是 `HttpClient` 的实现细节；处理器自己的取消没有这个内部异常，仍会冒出去。
4. **登记新错误码区分超时**：否决。调用方对超时与连不上的处理相同，`reason` 已能区分；新码要先改规范。

## 决策

1. `SendAsync` 增加 `catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)`，与 `HttpRequestException` 走同一条路：记 Warning（带完整异常），返回 `PROTOCOLS_UNAVAILABLE_002`。
2. 超时的 `reason` 按 ADR-0115 只写类型全名：内部异常是 `TimeoutException` 时写 `System.TimeoutException`，否则写捕获到的取消异常的类型。连接失败与地址被策略拒绝的 `reason` 不变。
3. 调用方的令牌取消时过滤条件不成立，`OperationCanceledException` 照常抛出，不记日志。
4. `PublishManyAsync` 的 batch 一次 POST，超时结果对整批每一项重复，与其他失败相同。
5. 日志模板改为 `The CloudEvents webhook of topic '{Topic}' could not be reached or did not answer in time.`，级别不变。

## 影响

- **调用方**：超时不再抛出，拿到 `PROTOCOLS_UNAVAILABLE_002`。为超时写了 `catch (TaskCanceledException)` 的代码不再走到那里，改为看结果；按处理器异常处理超时的消息改为按失败结果重试，重试与死信规则不变。
- **日志**：超时多一条 Warning，带完整异常；模板文字变了，按原文匹配的告警规则要更新。
- **规范**：错误码与登记不变。规范对 `PROTOCOLS_UNAVAILABLE_002` 的描述仍是「Webhook 无法连接」，范围比实现窄，见下文。
- **验证**（本机 Windows，Release）：
  - 新用例在改动前失败、改动后通过；`Protocols.CloudEvents.Tests` 全部通过。
  - `Protocols.CloudEvents` 与测试项目零警告构建；架构测试通过。

## 没有解决的

- 规范 `conventions/error-codes.md` 中 `PROTOCOLS_UNAVAILABLE_002` 的说明可补「或超时」，在规范仓库另行修订。
- 弹性策略（如 `AddStandardResilienceHandler`）的超时以策略库自己的异常抛出，不是 `OperationCanceledException`，仍会冒出去；要不要按异常类型识别第三方策略库，另议。
