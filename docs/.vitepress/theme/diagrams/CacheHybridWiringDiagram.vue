<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="Hybrid 只顶替 caching.local：ICache 换成 HybridObjectCache，L2 取被选中提供 caching.distributed 的 ISharedCache；L2 的存储有变更通知时订阅它" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div class="xd-box is-brand">
          <span class="xd-title">ICache → HybridObjectCache</span>
          <span class="xd-sub">HybridCachingFeature（caching.local@1 的 provider）</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box">
          <span class="xd-title">L1：LocalEntryTable</span>
          <span class="xd-sub">上限 LocalCapacity · 存活不超过 LocalTimeToLive</span>
          <span class="xd-sub">64 个条带的失效轮次</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">L2：ISharedCache</span>
          <span class="xd-sub">ICache.Store 就是 L2 的字节存储</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col xd-fill">
        <div class="xd-box is-left">
          <span class="xd-title">Caching.Redis</span>
          <span class="xd-sub">实现 ICacheChangeFeed：InvalidatesAcrossInstances = true</span>
        </div>
        <div class="xd-box is-left is-muted">
          <span class="xd-title">Caching.Remote</span>
          <span class="xd-sub">无变更通知：旧值窗口 LocalTimeToLive</span>
        </div>
        <div class="xd-box is-left is-muted">
          <span class="xd-title">Caching.InMemory（单实例）</span>
          <span class="xd-sub">无变更通知；绕过 L1 的写入要等 LocalTimeToLive</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">ISharedCache 本身不变</span>
          <span class="xd-sub">要强一致的键直接用它，不经 L1</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
