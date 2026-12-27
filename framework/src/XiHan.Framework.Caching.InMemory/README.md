# XiHan.Framework.Caching.InMemory

## 关于

`XiHan.Framework.Caching.InMemory` 是缓存的默认实现：没有显式提供程序时，进程内缓存与「共享」缓存都由它承担。只在单实例部署下正确，适合开发、测试与单进程应用。

## 主要特性

* 有界 LRU，满时淘汰最久未访问的条目
* 绝对或滑动过期，都不设时用缺省存活时间
* `GetOrCreateAsync` 合并同键并发：同时未命中只执行一次工厂；回源期间这个键被写入或删除时，那次回源的结果不会再写回
* 同时提供分布式锁、幂等中间件与进程内的限流存储（分区数有上限，满时淘汰最久没用的分区）
* 健康项在条目数达到上限时报告降级

## 如何使用

### 安装

```bash
dotnet add package XiHan.Framework.Caching.InMemory
```

### 使用

`Profiles.Standard` 与 `Profiles.Full` 已包含本包；单独装配时：

```csharp
builder.AddXiHan(xihan => xihan.UseFeature<InMemoryCachingFeature>());
```

```json
{ "XiHan": { "Caching": { "InMemory": { "MaxEntries": 10000, "DefaultTimeToLiveSeconds": 300 } } } }
```

类型化缓存直接存对象引用、不序列化，调用方不得修改取回的对象。多实例部署换 `Caching.Redis`。

## 主要类型

此库提供的主要类型：

* `InMemoryCachingFeature`：启用入口
* `InMemoryCachingOptions`：条目上限、缺省存活时间与限流分区上限
* `InMemoryCacheStore`：字节存储
* `InMemoryObjectCache`：类型化缓存
* `InMemoryRateLimitStore`：限流存储

## 更多文档

* [概念文档](https://framework.docs.xihanfun.com/packages/caching-inmemory)

## 相关包

* 缓存抽象：[XiHan.Framework.Caching.Abstractions](https://www.nuget.org/packages/XiHan.Framework.Caching.Abstractions)
* Redis 实现：[XiHan.Framework.Caching.Redis](https://www.nuget.org/packages/XiHan.Framework.Caching.Redis)

## 反馈与贡献

`XiHan.Framework.Caching.InMemory` 以 [MIT 许可证](https://licenses.nuget.org/MIT) 开源。欢迎到 [GitHub 仓库](https://github.com/XiHanFun/XiHan.Framework) 提交问题和贡献。
