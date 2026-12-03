<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

// 横轴：0 秒在 x = 170，每 6 秒 130 像素
const x = (seconds: number) => 170 + (seconds / 6) * 130;
const ticks = [0, 6, 12, 18, 24];
const rows = [
  { y: 100, label: "第 1 次 · t = 0", now: 0, from: 0, to: 6, allowed: true, note: "放行，TAT = 6 秒" },
  { y: 160, label: "第 2 次 · t = 0", now: 0, from: 6, to: 12, allowed: true, note: "放行，TAT = 12 秒" },
  { y: 220, label: "第 3 次 · t = 0", now: 0, from: 12, to: 18, allowed: false, note: "超出容量：拒绝，RetryAfter = 6 秒" },
  { y: 280, label: "第 4 次 · t = 6", now: 6, from: 12, to: 18, allowed: true, note: "放行，TAT = 18 秒" },
];
</script>

<template>
  <XdFigure caption="GCRA 每个分区只记一个理论到达时刻 TAT：一次取许可把它推后一个间隔 T，推后的结果离现在超过容量 T × Burst 就拒绝；图中 PermitLimit = 10、Period = 60 秒、Burst = 2" :min-width="780">
    <svg class="xd-svg" width="760" height="350" viewBox="0 0 760 350" role="img" aria-label="GCRA 判定示例的时间轴">
      <text class="xd-s-sub" x="170" y="24">间隔 T = Period / PermitLimit = 6 秒，容量 = T × Burst = 12 秒</text>

      <line class="xd-s-line" :x1="x(0)" y1="52" :x2="x(24)" y2="52" />
      <g v-for="tick in ticks" :key="tick">
        <line class="xd-s-line" :x1="x(tick)" y1="46" :x2="x(tick)" y2="58" />
        <text class="xd-s-sub" :x="x(tick)" y="74" text-anchor="middle">{{ tick }} 秒</text>
      </g>

      <g v-for="row in rows" :key="row.label">
        <text class="xd-s-text" x="16" :y="row.y + 4">{{ row.label }}</text>
        <rect :class="row.allowed ? 'xd-s-brand' : 'xd-s-group'" :x="x(row.from)" :y="row.y - 12" :width="x(row.to) - x(row.from)" height="24" rx="4" />
        <text class="xd-s-mono" :x="(x(row.from) + x(row.to)) / 2" :y="row.y + 4" text-anchor="middle">+T</text>
        <line class="xd-s-line is-dash" :x1="x(row.now + 12)" :y1="row.y - 20" :x2="x(row.now + 12)" :y2="row.y + 20" />
        <text :class="row.allowed ? 'xd-s-sub' : 'xd-s-accent'" :x="x(row.from)" :y="row.y + 30">{{ row.note }}</text>
      </g>

      <text class="xd-s-sub" x="170" y="330">虚线是这次的「现在 + 容量」；方块右端越过虚线即拒绝，拒绝时 TAT 不变</text>
    </svg>
  </XdFigure>
</template>
