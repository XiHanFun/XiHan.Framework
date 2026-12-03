<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内存实现每个实例各记一份分区状态，副本数翻倍额度也翻倍；Redis 实现在服务端一次脚本完成判定，所有实例共用一份额度" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">Caching.InMemory：InMemoryRateLimitStore</span>
        <div class="xd-col">
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">实例 1</span>
              <span class="xd-sub">分区 p：10 次 / 分钟</span>
            </div>
            <div class="xd-box">
              <span class="xd-title">实例 2</span>
              <span class="xd-sub">分区 p：10 次 / 分钟</span>
            </div>
          </div>
          <span class="xd-note">调用方实际拿到 20 次 / 分钟；按宿主 TimeProvider 计时；分区数上限 RateLimitPartitions</span>
        </div>
      </div>
      <div class="xd-group is-brand xd-fill">
        <span class="xd-group-label">Caching.Redis：RedisRateLimitStore</span>
        <div class="xd-col">
          <div class="xd-row">
            <div class="xd-box"><span class="xd-title">实例 1</span></div>
            <div class="xd-box"><span class="xd-title">实例 2</span></div>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">一次 Lua 脚本：TIME → 判定 → SET PX</span>
            <span class="xd-sub"><code>&lt;KeyPrefix&gt;ratelimit:&lt;规则名&gt;:&lt;散列&gt;</code></span>
          </div>
          <span class="xd-note">分区 p 合计 10 次 / 分钟；时间取服务端，实例时钟偏差不影响判定</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
