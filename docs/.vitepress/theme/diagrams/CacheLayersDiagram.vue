<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="业务代码只面对 ICache 与 ISharedCache；Provider 只实现字节存储 ICacheStore，锁、幂等与 IDistributedCache 都建在同一个存储的原子原语上" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div class="xd-layer">
          <span class="xd-layer-name">业务代码</span>
          <span class="xd-layer-body">特性里的服务 · <code>GenerationCache&lt;T&gt;</code> · 框架的授予、租户目录与翻译缓存</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-layer is-brand">
          <span class="xd-layer-name">类型化缓存</span>
          <span class="xd-layer-body"><code>ICache</code>（caching.local） · <code>ISharedCache</code>（caching.distributed）</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-grid" style="--xd-cols: 3">
          <div class="xd-box">
            <span class="xd-title">InMemoryObjectCache</span>
            <span class="xd-sub">存对象引用，不序列化</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">SerializingCache</span>
            <span class="xd-sub">ICacheSerializer + 字节存储</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">HybridObjectCache</span>
            <span class="xd-sub">L1 对象表 + L2 ISharedCache</span>
          </div>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-layer is-brand">
          <span class="xd-layer-name">字节存储</span>
          <span class="xd-layer-body"><code>ICacheStore</code>：Get · Set · TryAdd · Remove · TryRemove · TryRefresh · 批量</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-grid" style="--xd-cols: 3">
          <div class="xd-box">
            <span class="xd-title">InMemoryCacheStore</span>
            <span class="xd-sub">进程内有界 LRU</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">RedisCacheStore</span>
            <span class="xd-sub">StackExchange.Redis</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">RemoteCacheStore</span>
            <span class="xd-sub">进程外插件 cache-entries.*</span>
          </div>
        </div>
      </div>
      <div class="xd-col side">
        <div class="xd-group">
          <span class="xd-group-label">建在存储原语上</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">StoreDistributedLock</span>
              <span class="xd-sub">TryAdd · TryRefresh · TryRemove</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">IdempotencyMiddleware</span>
              <span class="xd-sub">TryAdd 标记 · Set 记录</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">CacheStoreDistributedCache</span>
              <span class="xd-sub">.NET IDistributedCache 适配</span>
            </div>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">另一个契约</span>
          <div class="xd-box is-left">
            <span class="xd-title">IRateLimitStore</span>
            <span class="xd-sub">内存、Redis 提供；远程不提供</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.side {
  width: 230px;
}
</style>
