<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const levels = [
  { name: "处理器分开", body: "命令与查询走不同的入口，同一个模型、同一个库", tag: "框架提供", brand: true },
  { name: "读写模型分开", body: "写经聚合与仓储，读直接投影成响应对象，仍是同一个库", tag: "框架提供", brand: true },
  { name: "读走只读副本", body: "主库写、从库读，复制延迟带来最终一致", tag: "SqlSugar Provider", brand: true },
  { name: "独立读模型", body: "事件驱动地更新反范式表、搜索索引或缓存", tag: "应用组合", brand: false },
  { name: "事件溯源", body: "写端只存事件，当前状态与读模型都由事件推出", tag: "框架不提供", brand: false },
];
</script>

<template>
  <XdFigure caption="命令与查询的分离可以停在任何一级，越往下读写越独立，代价是更多的基础设施与更长的一致性延迟" :min-width="680">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div v-for="level in levels" :key="level.name" class="xd-layer" :class="{ 'is-brand': level.brand }">
          <span class="xd-layer-name">{{ level.name }}</span>
          <span class="xd-layer-body">{{ level.body }}</span>
          <span class="xd-tag" :class="{ 'is-brand': level.brand }">{{ level.tag }}</span>
        </div>
      </div>
      <div class="xd-col axis">
        <span class="xd-note">分离程度与成本</span>
        <span class="xd-arrow is-down tall" />
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.axis {
  align-items: center;
  justify-content: center;
}

.tall {
  height: 180px;
}
</style>
