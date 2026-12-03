<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const segments = [
  { bits: 1, name: "符号位", range: "恒为 0", span: "63", brand: false },
  { bits: 41, name: "时间戳", range: "自 Epoch 起的毫秒，约 69.7 年", span: "62–22", brand: true },
  { bits: 10, name: "机器位", range: "0–1023", span: "21–12", brand: false },
  { bits: 12, name: "序列", range: "同一毫秒内 0–4095", span: "11–0", brand: false },
];
</script>

<template>
  <XdFigure caption="雪花标识是一个非负的 64 位整数：高位是时间，所以按生成时间有序；机器位保证多实例之间不重复" :min-width="760">
    <div class="xd-col">
      <div class="xd-row bar">
        <div
          v-for="segment in segments"
          :key="segment.name"
          class="xd-box segment"
          :class="{ 'is-brand': segment.brand, 'is-muted': segment.bits === 1 }"
          :style="{ flexGrow: Math.max(segment.bits, 6) }"
        >
          <span class="xd-title">{{ segment.name }}</span>
          <span class="xd-sub">{{ segment.bits }} 位 · 位 {{ segment.span }}</span>
          <span class="xd-sub">{{ segment.range }}</span>
        </div>
      </div>
      <div class="xd-row is-top">
        <span class="xd-tag">TimestampShift = 22</span>
        <span class="xd-tag">WorkerIdShift = 12</span>
        <span class="xd-tag">MaxWorkerId = 1023</span>
        <span class="xd-tag">MaxSequence = 4095</span>
        <span class="xd-tag is-brand">缺省 Epoch 2026-01-01T00:00:00Z</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.bar {
  gap: 4px;
}

.segment {
  flex-basis: 0;
  min-width: 0;
}
</style>
