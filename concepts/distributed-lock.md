来源：https://framework.docs.xihanfun.com/concepts/distributed-lock

# 分布式锁

这一页讲分布式锁的原理与边界：互斥、租约、续约、围栏令牌，锁会怎样丢、丢了怎么办，以及什么时候根本不该用锁；再对应到本框架的租约锁 API、领导选举与 Idempotency 阶段。读完你能判断一个并发问题该交给锁、数据库约束还是幂等键，并写出失锁即停的锁代码。

## 概念

单进程里的锁（`lock`、`SemaphoreSlim`）只管住本进程的线程。应用部署成多个实例后，「同一时刻只让一个执行者做某件事」需要一个所有实例都能访问的协调点，这就是分布式锁：大家去同一个地方抢同一个名字，抢到的才能做。

### 互斥与租约

锁的核心是一次原子的「不存在才写入」：写成功就是拿到了锁，键已存在就是别人持有。难点在于持有者可能崩溃、断网，永远不来释放。所以分布式锁几乎都是**租约**：拿锁时同时给一个存活时间，到期自动让出。租约解决了「持有者死掉锁就永远卡住」，也带来新问题：工作没做完，租约先到期了。

- **续约**：持有者在租约到期前定期延长它。续约必须核对「锁还是我的」，所以每次获取都生成一个随机令牌存在锁里，续约与释放都按令牌比较，否则会续上或删掉别人的锁。
- **存活时间的取舍**：太短，正常的工作也会超时失锁；太长，持有者崩溃后别人要等很久。常见做法是给一个不长的存活时间，再按它的三分之一左右自动续约。

### 锁会丢

即使续约写得正确，锁仍可能在持有者不知情时丢失：

- 进程停顿：长时间的垃圾回收、虚拟机被挂起、容器被冻结。停顿期间续约发不出去，醒来时租约早已到期、锁已在别人手里，而它正准备接着写。
- 网络隔离：持有者与锁存储断开，续约失败，但它与数据库之间仍然连通。
- 存储故障切换：锁写在主节点、还没复制到从节点时发生切换，新主节点上没有这把锁，别人又能拿到。

> 图：租约锁挡不住进程停顿：A 停顿期间租约到期、B 拿到了锁，A 醒来后的写入只能靠数据层的条件写拒绝

这些情况下，两个执行者会短暂地同时认为自己持有锁。能做的只有两件事：持有者尽早发现失锁并停止工作；被保护的资源自己拒绝过期的写入。

### 围栏令牌

围栏令牌（fencing token）是第二件事的经典做法：锁服务每授予一次锁就发一个**单调递增**的号码，持有者写入资源时带上它，资源记下见过的最大号码，拒绝更小的。上图里，B 拿锁时的号码比 A 大，A 醒来后带着旧号码写入，就会被拒绝。它要求资源一侧参与校验，锁本身做不到。

没有单调号码时，同样的效果可以用资源自己的**条件写**实现：乐观并发的版本戳、「只在状态仍是待结算时才更新」的条件更新、唯一约束。它们让第二个执行者的写入在数据层失败，不依赖锁是否还在。

### 效率锁与正确性锁

用锁之前先问：两个执行者同时做了，后果是什么？

- **只是浪费**（重复生成同一份报表、重复刷新缓存）：这是效率锁，偶尔失效可以接受，租约锁足够。
- **会出错**（重复扣款、超卖）：这是正确性锁，单靠租约锁不够，数据层必须有条件写、唯一约束或幂等这类最后防线。

### 解决什么问题

- 多实例下只让一个实例执行定时任务、补偿任务、重建索引。
- 对同一个业务对象的复杂操作串行化，避免并发踩踏。
- 分配稀缺的独占资源，如雪花 ID 的机器位。

## 优缺点与适用场景

| 优点 | 缺点 |
| --- | --- |
| 跨实例互斥，用法直观 | 不能在所有故障下保证互斥 |
| 租约到期自动让出，持有者崩溃不会永久卡住 | 存活时间难估，太短失锁、太长恢复慢 |
| 能保护数据库以外的资源（文件、外部接口） | 引入对锁存储的依赖，它不可用时工作就停 |
| | 锁粒度粗时成为全局瓶颈，排队等待浪费资源 |

适合：

- 避免重复劳动的后台工作。
- 保护数据库约束表达不了的复合操作，且数据层另有防重。
- 资源本身不支持条件写，又必须串行访问。

不适合：

- 数据库一条条件更新或唯一约束就能解决的并发：直接用数据库。
- 同一请求被重复提交：用幂等键去重，不用锁。
- 要在多个实例间选出一个长期的「领导者」：用领导选举。
- 同一对象的消息要按顺序处理：用按分区键有序的流，让同一对象只在一个消费者上处理。
- 高频、短临界区的热点：锁的往返开销与排队会比工作本身还贵。

## 怎么取舍

| 问题 | 优先考虑 |
| --- | --- |
| 防止两个请求把同一行改坏 | 乐观并发（版本戳）或条件更新 |
| 防止重复插入 | 唯一约束 |
| 客户端超时重试导致重复下单 | 幂等键 |
| 定时任务在多实例上只跑一份 | 调度器自带的集群互斥；自己写的后台循环用锁或领导选举 |
| 长期只有一个实例负责某件事 | 领导选举 |
| 同一对象的事件串行处理 | 有序流 + 分区键 |
| 以上都不合适，必须跨实例互斥 | 租约锁 + 自动续约 + 失锁即停 + 数据层防重 |

建议：

- 能用数据库保证的不要用锁；用锁时把它当成「减少冲突」的手段，正确性交给数据层。
- 资源名按被保护的对象取，粒度尽量细，带上租户。
- 长任务拿不到锁就跳过，不要让很多实例排队等同一把锁。
- 永远处理失锁：把失锁通知接到工作的取消令牌上。

## 本框架怎么落地

### 租约锁

`IDistributedLock` 属于 `caching.distributed@1` 能力，实现 `StoreDistributedLock` 建在缓存的字节存储上，所以内存、Redis、远程三个 Provider 都有它：

| 动作 | 实现 |
| --- | --- |
| 获取 | 对键 `lock:<资源>` 做 `TryAddAsync`（不存在才写入），值是本次获取随机生成的令牌，带存活时间 |
| 续约 | `TryRefreshAsync`：令牌仍相同才把到期时刻重设为现在加存活时间 |
| 释放 | `TryRemoveAsync`：令牌仍相同才删除，删不掉别人的锁 |

API 分两层：

- `TryAcquireAsync(resource, timeToLive, ct)` 返回 `Maybe<LockHandle>`，被占用时无值；扩展方法 `AcquireAsync` 返回 `Result<LockHandle>`，被占用是 `CACHING_CONFLICT_001`（HTTP 409）。
- 带 `LockOptions` 的重载（Preview）加上等待与自动续约：`WaitTime` 是被占用时最多等多久（缺省只试一次，等到截止仍被占用是 `CACHING_CONFLICT_004`），`RetryInterval` 是等待中的重试间隔（缺省 100 毫秒），`RenewInterval` 是自动续约的间隔，必须小于存活时间的一半。句柄的 `Lost` 是失锁通知：续约失败、或到了本地记录的到期时刻还没续上，它就取消。

资源名是 `CacheKey`，从字符串创建要写 `new CacheKey(...)`。锁不可重入，句柄必须释放（`await using`）。下面的结算任务按租户互斥、自动续约，失锁即停：

```csharp
using Microsoft.Extensions.Logging;
using XiHan.Framework.Caching.Abstractions.Locking;
using XiHan.Framework.Caching.Abstractions.Stores;
using XiHan.Framework.Primitives;

public sealed class SettlementRunner(IDistributedLock locks, TimeProvider clock, ILoggerFactory loggerFactory)
{
    public async ValueTask<Result> RunAsync(string tenantId, Func<CancellationToken, ValueTask> settle, CancellationToken cancellationToken)
    {
        // 租约 30 秒，每 10 秒自动续一次；被占用时最多等 2 秒
        var ttl = TimeSpan.FromSeconds(30);
        var options = new LockOptions(ttl) { WaitTime = TimeSpan.FromSeconds(2), RenewInterval = ttl / 3 };
        var acquired = await locks.AcquireAsync(new CacheKey($"settlement:{tenantId}"), options, clock, loggerFactory, cancellationToken);
        if (!acquired.TryGetValue(out var handle))
        {
            return acquired.Error!;
        }

        await using (handle)
        {
            // 续期失败（失锁）时取消工作，不在没有锁的情况下继续写
            using var guarded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, handle.Lost);
            await settle(guarded.Token);
        }

        return Result.Success();
    }
}
```

完整的成员表、失锁日志与错误码见[分布式锁与幂等](/caching/locks)。

### 边界：没有围栏令牌

框架的锁令牌是随机生成的，只用来核对「锁还是不是我的」，不是单调递增的号码，框架里也没有按令牌拒绝过期写入的资源。所以上面讲的停顿、隔离与故障切换，框架的租约锁同样挡不住。数据层的防线用持久化子系统现成的条件写：

- 实体实现 `IHasConcurrencyStamp`，新增与更新时戳会刷新；带着旧戳更新的一方得到 `PERSISTENCE_CONFLICT_001`，见[仓储读写](/persistence/repositories#并发戳)。
- 并发新增同一标识，后提交的一方以 `PERSISTENCE_CONFLICT_002` 失败，不会静默覆盖。

失锁之后的写入照样能执行，是否被拒绝取决于这层防线。

### 存储决定互斥范围

`Profiles.Standard` 自带的内存实现只在本进程内互斥，部署多个实例前必须装 `Caching.Redis` 或 `Caching.Remote`。锁的键与普通缓存条目在同一个存储里：Redis 的内存满了、配置了会淘汰键的策略时，锁键也可能被淘汰；Redis 主从切换可能丢掉刚写的锁。这些都是「锁会丢」的具体来源，再次说明正确性要放在数据层。

### 领导选举

需要「长期由一个实例负责」时，用调度子系统的 `ILeaderElection`：`TryAcquireAsync(resource, timeToLive)` 授予 `LeaderLease`，被他人持有时返回 `SCHEDULING_CONFLICT_002`，持有者用 `RenewAsync` 续约。实现有进程内、数据库（一行记录，用并发戳裁决）与 Kubernetes Lease 三种。调度器自己用它决定谁按计划运行集群唯一的作业，用数据库存储时每条到期的触发器由各节点原子抢占，见[集群与管理](/scheduling/cluster#领导选举)。

### Idempotency 阶段

重复提交不是锁要解决的问题。执行管道的 Idempotency 阶段在 Validate 之后、Transaction 之前：调用的 Baggage 带 `xihan.idempotency-key` 时，按（租户、主体、键）在共享缓存里去重。

- 首次调用写入「处理中」标记（存活 `InProgressTimeToLiveSeconds`，缺省 60 秒）再执行，完成后换成结果并保留 `TimeToLiveSeconds`（缺省 86400 秒）。
- 处理中的重复调用返回 `CACHING_CONFLICT_002`；已完成的直接回放首次的结果，处理器不会被再次执行。
- 处理器抛出异常时清除标记，允许重试；返回失败的结果同样会被回放。

它与锁共用同一个字节存储与同一个原子原语，配置节是 `XiHan:Caching:Idempotency`，见[分布式锁与幂等](/caching/locks#幂等键的处理流程)。消息派发不写幂等键，消费端的去重见[事件驱动](/concepts/event-driven#至少一次与幂等处理器)。

### 框架不提供的

| 框架不提供 | 应用可以这样做 |
| --- | --- |
| 围栏令牌 | 用版本戳、条件更新或唯一约束在数据层拒绝过期写入 |
| 可重入锁 | 把句柄沿调用链传下去，不在内层再获取 |
| 公平排队（先到先得） | 等待获取不排队；需要排序时把工作放进队列，由消费者串行处理 |
| 读写锁、信号量 | 按需要用多个资源名或数据库的行锁组合 |
| 基于多数派的锁（多个独立 Redis 节点） | 正确性要求高时不要依赖锁，交给数据层 |

## 常见问题

### 存活时间设多长

比工作的正常耗时长一截，并打开自动续约（间隔取存活时间的三分之一）。存活时间决定的是持有者崩溃后别人要等多久，而不是工作能跑多久。

### 拿到锁之后还要不要防重

要。锁只能减少两个执行者同时工作的概率，停顿、断网与故障切换都会让它失效。会造成错误结果的写入，必须由数据层的条件写或唯一约束兜底。

### 单实例开发时锁能用吗

能。内存实现在单进程里行为一致，便于开发与测试；换成 Redis 之后代码不变，互斥范围扩大到所有实例。

### 锁和幂等键有什么区别

锁让不同的执行者不要同时做同一件事；幂等键让同一个业务意图被提交多次时只执行一次。用户双击下单用幂等键，几个实例同时跑同一个定时任务用锁或调度器的集群互斥。

## 延伸阅读

- 站内：[分布式锁与幂等](/caching/locks)、[集群与管理](/scheduling/cluster)、[仓储读写](/persistence/repositories)、[执行管道](/startup/pipeline)、[Caching.Abstractions 包](/packages/caching-abstractions)
- 相关概念：[缓存](/concepts/caching)、[消息队列](/concepts/message-queue)、[事件驱动](/concepts/event-driven)、[管道与中间件](/concepts/middleware)
- [领导人选举模式](https://learn.microsoft.com/zh-cn/azure/architecture/patterns/leader-election)、[处理并发冲突（EF Core）](https://learn.microsoft.com/zh-cn/ef/core/saving/concurrency)
- [Redis 分布式锁](https://redis.io/docs/latest/develop/clients/patterns/distributed-locks/)、[Kubernetes 租约](https://kubernetes.io/zh-cn/docs/concepts/architecture/leases/)
- 维基百科：[互斥锁](https://zh.wikipedia.org/wiki/互斥锁)、[幂等](https://zh.wikipedia.org/wiki/冪等)
