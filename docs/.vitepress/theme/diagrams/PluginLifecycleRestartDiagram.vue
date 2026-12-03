<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const happy = ["Declared", "Resolved", "Configured", "Ready"];
</script>

<template>
  <XdFigure caption="插件状态与原语层 LifecycleState 一致；故障进入 Failed 后按 1、2、4 … 秒退避重启，上限 60 秒，时间窗内次数用完后台即停止重试" :min-width="820">
    <div class="xd-col is-center">
      <div class="xd-row">
        <template v-for="(state, index) in happy" :key="state">
          <div class="xd-box state" :class="{ 'is-brand': state === 'Ready' }">{{ state }}</div>
          <span v-if="index < happy.length - 1" class="xd-arrow" />
        </template>
        <span class="xd-arrow-label">健康<span class="xd-arrow" /></span>
        <div class="xd-box state">Degraded</div>
        <span class="xd-arrow-label">Stop<span class="xd-arrow" /></span>
        <div class="xd-box state">Draining</div>
        <span class="xd-arrow" />
        <div class="xd-box state">Stopped</div>
      </div>
      <span class="xd-arrow-label">握手、配置、启动失败 · 进程退出 · 健康连续失败 · 停止超时<span class="xd-arrow is-down" /></span>
      <div class="xd-row">
        <div class="xd-box is-brand state">Failed</div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">退避</span>
          <span class="xd-sub">2 的 n 次方秒，最多 60 秒</span>
          <span class="xd-sub">期间调用 <code>PLUGINS_UNAVAILABLE_001</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">重启</span>
          <span class="xd-sub">新进程或新实例、新会话</span>
          <span class="xd-sub">重新握手，声明须与首次一致</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted">
          <span class="xd-title">窗口内满 RestartLimit 次</span>
          <span class="xd-sub">后台停止重试，停在 Failed</span>
          <span class="xd-sub">之后的调用按需再试一次启动</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.state {
  min-width: 84px;
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
}
</style>
