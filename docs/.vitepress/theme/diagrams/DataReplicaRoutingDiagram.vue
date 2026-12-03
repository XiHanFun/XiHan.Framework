<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const routes = [
  { who: "只读工作单元", how: "动词 get / list，或 IsReadOnly = true", target: "从库", replica: true },
  { who: "只读工作单元 + ReadsPrimary", how: "要立即读到刚写的数据", target: "主库", replica: false },
  { who: "会写的工作单元", how: "第一次写入之前的读也算", target: "主库", replica: false },
  { who: "工作单元之外直接用客户端", how: "事务外的读 → 从库；事务内与写入 → 主库", target: "主库 / 从库", replica: false },
];
</script>

<template>
  <XdFigure caption="读写分离按工作单元路由：只有只读工作单元的读走从库；探测把不可读的从库摘除，全部不可读时读回到主库" :min-width="740">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div v-for="route in routes" :key="route.who" class="xd-row">
          <div class="xd-box is-left xd-fill">
            <span class="xd-title">{{ route.who }}</span>
            <span class="xd-sub">{{ route.how }}</span>
          </div>
          <span class="xd-arrow" :class="{ 'is-brand': route.replica }" />
          <div class="xd-box target" :class="{ 'is-brand': route.replica }">{{ route.target }}</div>
        </div>
      </div>
      <div class="xd-group probe">
        <span class="xd-group-label">从库探测（Replicas:*）</span>
        <div class="xd-col">
          <div class="xd-box is-left"><span class="xd-sub">每 HealthCheckIntervalSeconds（30）探一次</span></div>
          <div class="xd-box is-left"><span class="xd-sub">不可读 → 摘除；全部不可读 → 读回主库</span></div>
          <div class="xd-box is-left"><span class="xd-sub">恢复后过 FailureCooldownSeconds（120）才放回</span></div>
          <div class="xd-box is-left"><span class="xd-sub">健康项 persistence.sqlsugar.replicas：有从库不可读为 Degraded</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.target {
  min-width: 88px;
}

.probe {
  width: 250px;
}
</style>
