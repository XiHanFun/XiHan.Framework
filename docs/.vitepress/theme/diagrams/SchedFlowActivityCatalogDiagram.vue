<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  { name: "控制流", brand: true, items: ["Start", "End", "Terminate", "Decision", "Parallel", "Join", "Fault"] },
  { name: "数据", brand: false, items: ["SetVariable", "Log"] },
  { name: "等待", brand: true, items: ["Delay", "WaitSignal", "EventGateway", "UserTask"] },
  { name: "调用", brand: false, items: ["Http", "ExternalTask", "PublishEvent", "SubWorkflow", "ForEach"] },
  { name: "补偿", brand: false, items: ["Compensate"] },
];
</script>

<template>
  <XdFigure caption="内置活动按用途分组：控制流决定走哪条路，等待类以书签挂起，调用类与外部系统、子流程打交道" :min-width="820">
    <div class="xd-grid" style="--xd-cols: 5">
      <div v-for="group in groups" :key="group.name" class="xd-box is-left" :class="{ 'is-brand': group.brand }">
        <span class="xd-title">{{ group.name }}</span>
        <span v-for="item in group.items" :key="item" class="xd-sub"><code>{{ item }}</code></span>
      </div>
    </div>
  </XdFigure>
</template>
