<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="每个实例从 0 起逐个尝试锁资源，拿到的第一个空位就是它的机器位；租约自动续期，失锁即重新分配，期间拒绝生成" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box">
          <span class="xd-title">实例 A</span>
          <span class="xd-sub">试 0：拿到</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">实例 B</span>
          <span class="xd-sub">试 0 被占 → 试 1：拿到</span>
        </div>
        <div class="xd-box is-brand">
          <span class="xd-title">实例 C（新扩容）</span>
          <span class="xd-sub">试 0、1 被占 → 试 2：拿到</span>
        </div>
      </div>
      <div class="xd-arrow-label">
        <span>TryAcquireAsync</span>
        <span class="xd-arrow is-long" />
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">IDistributedLock（caching.distributed 的 Provider，如 Redis）</span>
        <div class="xd-col">
          <span class="xd-tag">persistence:snowflake:worker:0 → A</span>
          <span class="xd-tag">persistence:snowflake:worker:1 → B</span>
          <span class="xd-tag is-brand">persistence:snowflake:worker:2 → C</span>
          <span class="xd-tag">persistence:snowflake:worker:3 … 1023 空闲</span>
        </div>
      </div>
      <div class="xd-col lease">
        <div class="xd-box is-left">
          <span class="xd-title">续约</span>
          <span class="xd-sub">每隔存活时间的三分之一（缺省 10 秒）</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">失锁 Lost</span>
          <span class="xd-sub">续约失败、存储不可达或本地到期：没有机器位，NewId 抛 UNAVAILABLE_005，随即重新分配</span>
        </div>
        <div class="xd-box is-left is-muted">
          <span class="xd-title">1024 个全被占用</span>
          <span class="xd-sub">启动失败</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.lease {
  width: 230px;
}
</style>
