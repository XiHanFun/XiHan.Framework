<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "服务状态？", sub: "不在服务状态只释放租约" },
  { title: "同步代码作业", sub: "首个周期写入存储" },
  { title: "心跳", sub: "仅共享存储" },
  { title: "领导租约", sub: "续约，没有则获取" },
  { title: "维护", sub: "领导者：失联恢复、清历史" },
  { title: "取消", sub: "本节点被请求取消的运行" },
  { title: "本地触发器", sub: "RunOnEveryInstance 与本地重试" },
  { title: "抢占并运行", sub: "名额 = min(批量, 并发上限 − 运行中)" },
];
</script>

<template>
  <XdFigure caption="JobSchedulerEngine 每个轮询周期按固定顺序做八件事，周期间隔是 PollIntervalSeconds" :min-width="900">
    <div class="xd-row">
      <template v-for="(step, index) in steps" :key="step.title">
        <div class="xd-box" :class="{ 'is-brand': index === steps.length - 1 }">
          <span class="xd-title">{{ step.title }}</span>
          <span class="xd-sub">{{ step.sub }}</span>
        </div>
        <span v-if="index < steps.length - 1" class="xd-arrow" />
      </template>
    </div>
  </XdFigure>
</template>
