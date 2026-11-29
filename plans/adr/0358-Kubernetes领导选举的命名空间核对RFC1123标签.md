# ADR-0358 Kubernetes 领导选举配置的命名空间核对 RFC 1123 标签

## 状态

已采纳（`Scheduling.Kubernetes` 的 `KubernetesSchedulingOptions.Namespace` 改为在 init 时核对；公开 API 的签名、错误码、消息键与配置键不变，规范不变）。

## 日期

2026-11-29

## 背景

待办（ADR-0348，第十一轮）：`KubernetesSchedulingOptions.Namespace` 不核对文法。它写进 Lease 请求的路径（`/apis/coordination.k8s.io/v1/namespaces/<命名空间>/leases`），经 `Uri.EscapeDataString` 转义；不合文法的值到第一次请求 API Server 时才失败，孤立的代理项实测转成 `%EF%BF%BD`。同一个类的 `Lease` 已在 init 时核对 DNS 标签，`Holder` 拒收孤立的代理项（ADR-0348），只有 `Namespace` 什么都不查。

Kubernetes 的命名空间名按 RFC 1123 标签核对：小写字母、数字与连字符，首尾是字母或数字，至多 63 个字符，可以以数字开头。`Lease` 用的 `DnsLabel` 要求以字母开头（RFC 1035），不能直接拿来用。

## 备选

1. **init 时按 RFC 1123 标签核对，不合抛 `ArgumentException`**：采纳。与 `Lease`、`Holder` 同一种写法，构造选项或从配置读取即启动失败；`null` 表示没给、照旧按 Pod 约定解析。
2. **复用 `DnsLabel`**：否决。会拒收 `1shop` 这类合法的命名空间。
3. **解析出的值（ServiceAccount 挂载的文件、`POD_NAMESPACE`）也核对**：不做。这两处由 Kubernetes 写入，总是合法；手工设错的环境变量没有可报的参数，要另立错误码。照 `Holder` 的先例，按 Pod 约定解析出的值不核对。

## 决策

1. `Namespace` 的 init 访问器：值为 `null` 或匹配 `^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\z` 时收下，否则抛 `ArgumentException`（`The namespace '<值>' must be an RFC 1123 DNS label.`）。
2. `FromConfiguration` 照旧把空白当作没配；`ResolveNamespace` 改为只看 `Namespace` 是否为 `null`。
3. XML 文档与包文档的配置表写明文法与启动失败。

## 影响

- **对已有部署的行为变化（升级须知）**：配置或代码给出不合文法的 `Namespace` 时启动失败；以前启动照常、领导选举的请求失败。代码里给 `Namespace = ""`（以前当作没给）的也会抛出，改为不给或给 `null`。
- **公开 API**：签名不变（Preview）。
- **验证**：`Scheduling.Kubernetes.Tests` 新增一条（大写、下划线、点、首尾连字符、孤立的代理项、空串、空白、64 个字符都拒收；数字开头、63 个字符收下；配置里的空白照旧视为没配），修之前失败，修之后 13 条通过。
