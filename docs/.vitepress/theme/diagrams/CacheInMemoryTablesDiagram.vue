<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内存实现有三张互相独立的有界表；能力求解选中哪个能力，特性才把对应的契约接口指向它们" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div class="xd-group is-brand">
          <span class="xd-group-label">被选中提供 caching.local</span>
          <div class="xd-box is-left"><span class="xd-title">ICache</span><span class="xd-sub">→ InMemoryObjectCache</span></div>
        </div>
        <div class="xd-group is-brand">
          <span class="xd-group-label">被选中提供 caching.distributed</span>
          <div class="xd-col">
            <div class="xd-box is-left"><span class="xd-title">ISharedCache</span><span class="xd-sub">→ 同一个 InMemoryObjectCache</span></div>
            <div class="xd-box is-left"><span class="xd-title">ICacheStore · IDistributedLock · IDistributedCache</span><span class="xd-sub">→ InMemoryCacheStore</span></div>
            <div class="xd-box is-left"><span class="xd-title">IdempotencyMiddleware</span><span class="xd-sub">Idempotency 阶段</span></div>
            <div class="xd-box is-left"><span class="xd-title">IRateLimitStore</span><span class="xd-sub">→ InMemoryRateLimitStore；有规则才进管道</span></div>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col xd-fill">
        <div class="xd-box is-left">
          <span class="xd-title">InMemoryObjectCache</span>
          <span class="xd-sub">对象引用，不序列化 · 上限 MaxEntries · LRU</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">InMemoryCacheStore</span>
          <span class="xd-sub">字节，写入复制 · 上限 MaxEntries · LRU</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">InMemoryRateLimitStore</span>
          <span class="xd-sub">每个分区一个理论到达时刻 · 上限 RateLimitPartitions</span>
        </div>
        <div class="xd-box is-muted is-left">
          <span class="xd-title">健康项 caching.inmemory.capacity</span>
          <span class="xd-sub">前两张表任一满：Degraded（CACHING_UNAVAILABLE_002）</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
