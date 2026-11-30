# ADR-0368 入站 Webhook 协议适配

## 状态

已采纳（规范：新增 RFC-0025 与 `protocol/webhooks.md`，术语表与 `package-ids.md` 的 `Protocol` 加入 `Webhooks`，能力 `protocols.webhooks`，RFC-0003 调用来源新增协议 `webhooks`，登记 8 个错误码，`CHANGELOG.md` 未发布区一条 MINOR；框架：新包 `Protocols.Webhooks`，内核 `InvocationProtocols.Webhooks`）。

## 日期

2026-11-30

## 背景

操作的 HTTP 请求体只收 JSON（`OperationRequestBinder`，`PROTOCOLS_VALIDATION_012`）：表单与 `text/plain` 是浏览器跨站也能发的简单请求，这条规则用来防跨站，不放宽。

第三方回调（支付通知、短信回执、物流、代码托管平台的事件）却常常是表单或原始文本，签名在报文里，还要按对方的格式应答（纯文本 `success`、对方规定的 JSON）。应用只能逐个写绕过管道的端点：每个都要自己有界地读请求体、验签、进管道、应答，事务、审计与追踪接不上，报文也没有地方留底、出了问题不能重放。

CloudEvents 入站只收 CloudEvents 信封，租户与主体由发送方给出，端点要靠宿主加权限，适合可信的内部服务，不适合第三方。

## 备选

1. **新增协议适配器 `Protocols.Webhooks`，先改术语表与包 ID 文法**：采纳。第三方回调是独立的一种载体，有自己的端点、存储钩子与重放，单独成包、单独演进；`Protocol` 闭集加一个词。
2. **并入 `Protocols.Http`**：否决。HTTP 适配器的职责是把操作映射成路由，只收 JSON 是它的安全前提；把表单、原始文本与按对方格式应答放进去，两套规则在同一个包里互相牵制。
3. **放宽操作只收 JSON 的规则，允许操作声明接受表单**：否决。防跨站的规则一旦按操作开口，每个开口都要单独审查；第三方回调的签名也只能在原始报文上核对，反序列化之后已经算不出来了。

## 决策

1. **接收方**：`IWebhookReceiver` 声明请求体上限 `MaxBodyBytes` 与处理方式 `Processing`，实现 `VerifyAsync`（验签）、`DispatchAsync`（决定以服务身份调用哪个操作，返回 `WebhookDispatch.Invoke(...)` 或 `Ignore`，可带租户与业务键）、`WriteAckAsync`（按对方格式写响应）。类型在登记时给出：`services.AddWebhookReceiver<T>(kind)`，接收方是作用域服务，验签可以查数据库里的密钥，同一实现可以按不同类型登记多次，与 `AddMessageHandler<T>(topic)` 同一做法；类型文法 `^[a-z][a-z0-9]*(-[a-z0-9]+)*$`，最多 64 个字符，重复登记即装配失败。
2. **端点**：`MapXiHanWebhooks(prefix)`（缺省 `/webhooks`）以 `{prefix}/{kind}/{**subpath}` 映射 `GET` 与 `POST`，带 `PipelineBypassMetadata`、不经宿主管道：不认 `Authorization` 与 `Cookie`，身份只由验签确定，挂 `RequireXiHan*` 即启动失败。顺序：服务状态（503 `KERNEL_UNAVAILABLE_001`）→ 接收方（404 `PROTOCOLS_NOTFOUND_005`）→ 来源地址钩子 `IWebhookSourceFilter`（403 `PROTOCOLS_DENIED_002`，读请求体之前）→ 按接收方上限有界地读请求体（400 `PROTOCOLS_VALIDATION_017`）→ 写进存储（503 `PROTOCOLS_UNAVAILABLE_003`）→ 验签 → 处理。前几步的拒绝写成 Problem Details，之后交给接收方应答。名字照框架的端点扩展加 `XiHan`（与 `MapXiHanCloudEvents` 等一致）。
3. **原始报文** `InboundWebhook`：标识（UUID v7 的 `N` 格式）、类型、方法、路径、子路径、查询串、头（每个值一项，`Cookie` 不记）、原始请求体、来源地址、接收时刻；附带 `Header`、`ReadQuery`、`ReadForm`、`ReadText` 读法。验签的时效以接收时刻为准，重放才能再次通过。
4. **存储钩子** `IInboundWebhookStore`：`SaveAsync`、`RecordVerificationAsync`、`RecordProcessingAsync`、`FindManyAsync`（批量取）。缺省 `InMemoryInboundWebhookStore` 是有上限的环形缓冲（`StoreCapacity`，缺省 1000）；持久化实现由应用提供。写下失败即 503、不验签不处理；回写失败只记 Error 日志、不改变应答，回写不随请求取消而放弃。
5. **处理方式**：`Dispatch` 在请求内调用、结果决定应答；`Defer` 放进有上限的进程内后台队列（`DeferredCapacity`，缺省 1000）后立即应答，由特性启动的 `BackgroundLoop` 逐个处理，队列满即 `PROTOCOLS_UNAVAILABLE_004`、按失败应答。`Defer` 不经消息代理：报文已在存储里，进程停止时没处理完的以重放补上，适配器因此只依赖 `kernel.hosting`。
6. **服务身份**：内层调用在新作用域里经 `IOperationInvoker` 走完整管道，主体是方案 `Webhook`、ID 为接收方类型的服务主体，调用不带凭据；Baggage 的 `xihan.correlation` 是报文标识；派发给了租户即写 `xihan.tenant`，没给即声明平台调用；调用来源协议是新增的 `InvocationProtocols.Webhooks`（`webhooks`），目标是接收方类型，请求内带来源地址与 User-Agent，后台与重放没有。接收方在验签与派发里抛出的异常记 Error 日志、结果为 `KERNEL_UNEXPECTED_001`（`protocols.webhooks.receiver_failed`）。
7. **来源限流**：复用 ADR-0361 的分区限流，不另设一套：配一条 `Protocols` 含 `webhooks`、按 `address` 分区的规则；不放行即处理失败，按失败应答，报文与结果照常记下。
8. **重放**：`WebhookReplayer.ReplayAsync(ids)` 批量优先，逐项结果、按首次出现的顺序、重复只处理一次、空集合返回空；去重后超过 `MaxReplayBatchSize`（缺省 100）整次 `PROTOCOLS_VALIDATION_018`；存储读不出整次 `PROTOCOLS_UNAVAILABLE_003`；找不到 `PROTOCOLS_NOTFOUND_006`、类型没有接收方 `PROTOCOLS_NOTFOUND_005`；重新验签，处理次数在存储记下的上一次之上加 1。处理方必须幂等，框架不加幂等键。
9. 验签不通过的错误码 `PROTOCOLS_DENIED_003`（`protocols.webhooks.signature_invalid`）供接收方使用。

## 影响

- **对应用**：第三方回调不再写绕过管道的普通端点，改为登记接收方并映射 `MapXiHanWebhooks()`；内部操作通常只在进程内调用（`Expose` 为空），按服务主体判定权限；报文管理与重放接自己的持久化存储。
- **对 BasicApp**：B6「入站报文管理」实现持久化的 `IInboundWebhookStore`（头、请求体、来源地址、验签结果、处理结果与业务键），重放调 `WebhookReplayer`。
- **公开 API**：新包 `Protocols.Webhooks`（Preview）；内核 `InvocationProtocols` 加常量 `Webhooks`。
- **未做**：没有把本包放进 `Profiles.Full`（接收方要由应用登记，空装配没有用处）；不提供各家平台的接收方实现；没有一致性向量（行为都在 HTTP 与存储钩子上，没有跨语言的编码或文法）。
- **测试**：新测试工程覆盖表单、JSON、原始文本三种请求体，超限，验签失败，派发失败与操作失败的应答，不调用操作的握手，服务身份与来源，凭据不被解释、Cookie 不入库，来源地址钩子与 IPv4 映射，存储写不下，两种处理方式与后台队列满，同一报文重放（幂等）、重放重新验签、逐项结果与上限，以及内存存储的淘汰与回写。
