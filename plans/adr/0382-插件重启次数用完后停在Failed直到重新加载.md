# ADR-0382 插件重启次数用完后停在 Failed，直到重新加载

## 状态

已采纳。改动范围：
- `Plugins.Protocol`：共用的 `PluginLifecycle` 新增 internal 的 `IsRestartLimitReached`。
- `Plugins.OutOfProcess` 与 `Plugins.Wasm`：两个运行时的调用路径据此直接失败。

规范不变，公开面、错误码、消息键与配置键都不变。修订 ADR-0337「影响」里「不变的」最后一句。

## 日期

2026-12-03

## 背景

规范 `plugin/lifecycle.md` §6 写的是：`RestartLimit`（默认 5，按 10 分钟窗口计）内重启失败后停止重试，保持 `Failed`，直到宿主显式 `UnloadAsync` + `LoadAsync`。`plugin/wasm.md` §5 的重建同样按这一条。

.NET 的两个插件宿主在次数用完之后只停掉了后台重试。之后每来一次调用或投递，宿主都按需再启动一次插件：
- 进程外插件拉起一个进程。
- Wasm 插件重建一个实例。

## 查明的事实

- **出处**：两个宿主共用 `PluginLifecycle`（ADR-0260）。`RestartAsync` 在窗内次数达到上限时放开退避标志 `_restartPending`，注释写着「之后的调用可以按需再试一次启动」。
- **调用路径**：两个运行时的 `AcquireAsync` 只在 `_stopping` 或 `IsRestartPending` 时直接返回不可用。其余情况都进 `EnsureRunningAsync`，走一遍启动进程（或实例化）、握手、配置、启动。
- **以前的记录**：ADR-0337 的「影响」把这条行为记成「不变的」：「与进程外一样之后的调用可以按需再试一次（`PluginLifecycle` 原有的行为）」。文档站也照这条写：
  - `docs/plugins/out-of-process.md`
  - `docs/packages/plugins-outofprocess.md`
  - `docs/plugins/wasm.md`
  - `docs/packages/plugins-wasm.md`
- **后果**：
  - `RestartLimit` 实际上限制不了拉起的次数：配置错了的插件每来一次调用就启动一次进程、记一次失败，调用越多启动越密。
  - 调用方拿到的是那一次启动的错误（如配置这一步的 `PLUGINS_UNEXPECTED_001`），不是插件不可用。
  - 改正配置之后，下一次调用就把插件带起来，不必重新加载，与规范不符。
- **错误码**：规范 §6 没有单独写次数用完之后到达的调用得什么错误码，但别处已经写明：
  - `invocation.md` §1：调用到达时插件未 `Ready`，不是懒激活即 `PLUGINS_UNAVAILABLE_001`。
  - `conventions/error-codes.md`：`PLUGINS_UNAVAILABLE_001` 包括插件进程「已退出」。
  - 宿主已有的 `PluginLifecycle.Unavailable()` 就是这个错误：消息键 `plugins.process.unavailable`，参数带清单 ID 与此刻的状态。
- **重新加载**：
  - `UnloadAsync` 停止并释放运行时。
  - `LoadAsync` 新建运行时，连同新的 `PluginLifecycle`。
  - 计数因此从零开始，不用另做清零。
- **懒激活**：调用路径上的按需启动失败不排重启，也不计入 `RestartLimit`。§6「懒激活插件在首次调用时启动失败：该次调用失败，下一次调用再尝试启动」照旧成立。次数只会由后台重启用完。
- **复现**：两个新用例在改动前都失败。
  - 进程外：次数用完之后第一次调用得到 `PLUGINS_UNEXPECTED_001`，是按需拉起的进程配置失败。改动前另用一个临时探针核对：补上绑定之后再调用一次，插件被这次调用带到 `Ready`，重启次数仍是 1。
  - Wasm：同一处得到 `PLUGINS_UNEXPECTED_001`。

## 备选

1. **共用组件记下「次数已用完」，两个载体的调用路径据此直接失败**：采纳。
   - 节奏与计数本来就在 `PluginLifecycle` 里，「用完」是它的结论。
   - 两个载体只多一个判断，组件里没有载体分支（ADR-0260）。
2. **用完之后不放开退避标志，让 `IsRestartPending` 一直为真**：否决。
   - 一个标志表示两件事，诊断与用例分不出「在退避里」和「已经放弃」。
   - `ScheduleRestart` 等也靠它判断。
3. **只改进程外宿主，在 `PluginRuntime` 里自己记**：否决。
   - `wasm.md` §5 的重建同样按 `lifecycle.md` §6。
   - 只改一边又多出一处载体差异，违背 ADR-0260 与 ADR-0337 收拢两个宿主行为的方向。
4. **时间窗过去之后自动解除**：否决。规范写的是直到 `UnloadAsync` + `LoadAsync`；时间窗只用来计数。
5. **懒激活插件用完之后仍让调用按需再试**：否决。
   - §6 懒激活那一句说的是首次调用时的启动失败，那种失败不计入次数。
   - 次数用完只能来自后台重启，之后适用「保持 `Failed`，直到重新加载」。

## 决策

1. `PluginLifecycle`：
   - 次数用完时先置上 `_restartLimitReached`，再放开 `_restartPending`。
   - `IsRestartLimitReached` 一经置上不再清除。
   - `ScheduleRestart` 在用完之后什么都不做。
2. 两个运行时的 `AcquireAsync`：先读 `IsRestartPending`、再读 `IsRestartLimitReached`，任一为真即返回 `PluginLifecycle.Unavailable()`。这个读法与置标志的次序相反，不会两个都读成假。
3. 两个运行时的 `EnsureRunningAsync`：拿到生命周期锁之后，在「已在服务」的判断之后再判一次用完。
   - 用完即返回不可用，不启动进程、不重建实例。
   - 这样挡住的是在用完之前就过了 `AcquireAsync`、排在锁上的调用。
   - 已经在服务的进程或实例照常使用。
4. 调用与投递得到 `PLUGINS_UNAVAILABLE_001`，消息键 `plugins.process.unavailable`，参数带清单 ID 与 `state`（`Failed`）。投递与调用走同一个 `AcquireAsync`，结果相同。
5. 重新加载即 `UnloadAsync` + `LoadAsync`：新的运行时，重启次数从零开始。宿主不另提供「清零」入口。

## 影响

- **行为**：
  - 进程外插件与 Wasm 插件（Experimental）在时间窗内用完重启次数之后，调用与投递一律是 `PLUGINS_UNAVAILABLE_001`，以前是按需再启动一次、拿到那次启动的结果。
  - 改正配置之后插件不会自己起来，要 `UnloadAsync` 再 `LoadAsync`，或重启宿主。
  - `RestartLimit` 为 0 时，启动阶段失败的插件直接停在 `Failed`，直到重新加载。
  - 健康不变：插件 `Failed`，应用 `Degraded`。
- **公开面**：不变。`IsRestartLimitReached` 是 internal 的，PublicAPI 文件不动。
- **规范**：不改。实现回到规范写的行为。
- **文档**（照修好后的行为改写）：
  - `docs/plugins/out-of-process.md`：时限与重启表、失败降级表。
  - `docs/packages/plugins-outofprocess.md`：`RestartLimit`、「发现、重启与卸载」。
  - `docs/plugins/wasm.md`：失败情形表。
  - `docs/packages/plugins-wasm.md`：`RestartLimit`、失败情形表、排错一节。
  - `docs/configuration/options.md`、CLI 知识库 `configuration.json`、两个选项类的 XML 文档：`RestartLimit` 的说明补上「直到卸载再加载」。
  - 两个包的 README。
- **测试**：
  - `OutOfProcessPluginHostTests.RestartLimitReached_KeepsThePluginFailed_AndCallsAreUnavailable_UntilItIsReloaded`：上限 1，必需的绑定缺失。推过退避，唯一的一次重启同样失败、次数用完。之后的调用是 `PLUGINS_UNAVAILABLE_001`（`state` 为 `Failed`）。补上绑定再调用仍是不可用、没有进程、次数不变、应用 `Degraded`。卸载再加载之后 `Ready`、次数为 0、调用成功。再崩溃一次，重新加载后的这一次重启照常进行。
  - `WasmPluginBindingTests.Binding_FixedAfterTheRestartLimitIsReached_IsNotPickedUpByACall_UntilThePluginIsReloaded`：Wasm 上的同一套核对，配置失败来自有孤立代理项的绑定。
  - `PluginLifecycleTests`：`Restart_BacksOffFromOneSecondDoubling_AndStopsAtTheLimit` 补上用完之后 `IsRestartLimitReached` 为真。新增 `RestartLimitReached_StaysReached_AndScheduleRestartDoesNothing`：时间窗过去不解除；用完之后 `ScheduleRestart` 不再排；新的生命周期从零起。
- **验证**（本机 Windows，Release）：
  - 两个新的端到端用例改动前失败、改动后通过。
  - 改动的包（`Plugins.Protocol`、`Plugins.OutOfProcess`、`Plugins.Wasm`、`Cli`）与四个测试项目零警告构建。
  - `Plugins.OutOfProcess.Tests`、`Plugins.Wasm.Tests`、`Cli.Tests` 与 `Architecture.Tests` 全部通过（进程外项目有 4 个按平台跳过的用例，与改动前相同）。

## 没有解决的

- **最后一次重启失败与记下用完之间的一瞬**：那次重试期间到达、排在生命周期锁上的调用，可能在记下用完之前拿到锁，再按需启动一次。
  - 记下之后不再有这种调用。
  - 这与退避里已知的那一瞬同源：重试期间到达的调用与重试排同一把锁（ADR-0260，`WasmPluginBindingTests` 里有注释）。
  - 要彻底消除，得让载体在锁内得知重试的结论，改动面超出这一条。
- **进程外的 `EnsureRunningAsync` 拿到锁之后不再判 `IsRestartPending`**，Wasm 的会判。
  - 崩溃处理期间排在锁上的调用，可以在退避之前就拉起进程。
  - `PluginLifecycle.MarkRestartPending` 的说明假定载体会在锁内再判一次。
  - 与本条无关，另起一条处理。
- **规范没有逐字写出用完之后到达的调用得什么错误码**：这里按 `invocation.md` §1 与错误码登记表取 `PLUGINS_UNAVAILABLE_001`。`invocation.md` §1 对懒激活写的是「按 `lifecycle.md` 等待」，用完之后没有可等的启动，也按这个码处理。建议规范在 `lifecycle.md` §6 写明，见下。
- **建议的规范文字**（`plugin/lifecycle.md` §6 第二条之后，PATCH，写明）：

  > 重启次数用完之后（2026-12-03 写明，ADR-0382；以前 .NET 在次数用完之后只停掉后台重试，之后到达的每次调用与投递都按需再启动一次插件）：到达的调用与投递以 `PLUGINS_UNAVAILABLE_001` + `plugins.process.unavailable`（`state` 为 `Failed`）失败，宿主不按需启动进程或重建实例，懒激活插件也一样；时间窗过去不解除。`UnloadAsync` + `LoadAsync` 之后是新加载的插件，重启次数从零计。
