<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const instances = ["实例 A", "实例 B"];
</script>

<template>
  <XdFigure caption="两级缓存：每个实例一层有界的进程内缓存，共享一层 Redis；一个实例写入后，Redis 的变更通知让其他实例丢掉本地副本" :min-width="720">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div v-for="name in instances" :key="name" class="xd-group xd-fill">
          <span class="xd-group-label">{{ name }}</span>
          <div class="xd-col">
            <div class="xd-box">
              <span class="xd-title"><code>ICache</code></span>
              <span class="xd-sub"><code>HybridObjectCache</code></span>
            </div>
            <div class="xd-box is-brand">
              <span class="xd-title">L1 · 进程内</span>
              <span class="xd-sub">有界 LRU，最多存活 <code>LocalTimeToLive</code>，命中不出进程</span>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-note">L1 未命中读 L2 并回填；写与删先 L2 再 L1</span>
        <span class="xd-arrow is-down" />
        <span class="xd-arrow is-up" />
        <span class="xd-note">变更通知频道 <code>&lt;KeyPrefix&gt;__changes</code></span>
      </div>
      <div class="xd-row">
        <div class="xd-box is-brand l2">
          <span class="xd-title">L2 · Redis</span>
          <span class="xd-sub"><code>ISharedCache</code>，所有实例共用</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted">
          <span class="xd-title">数据库</span>
          <span class="xd-sub">两级都未命中才回源</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.l2 {
  min-width: 260px;
}
</style>
