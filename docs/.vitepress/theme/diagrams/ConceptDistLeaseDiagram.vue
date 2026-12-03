<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const rows = [
  { y: 72, title: "实例 A" },
  { y: 152, title: "锁存储" },
  { y: 232, title: "实例 B" },
  { y: 312, title: "数据库" },
];
</script>

<template>
  <XdFigure caption="租约锁挡不住进程停顿：A 停顿期间租约到期、B 拿到了锁，A 醒来后的写入只能靠数据层的条件写拒绝" :min-width="820">
    <svg class="xd-svg" width="800" height="390" viewBox="0 0 800 390" role="img" aria-label="租约到期与过期写入的时间线">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <text v-for="row in rows" :key="row.title" class="xd-s-title" x="78" :y="row.y + 4" text-anchor="end">{{ row.title }}</text>

      <!-- 实例 A -->
      <rect class="xd-s-brand" x="90" y="60" width="250" height="26" rx="4" />
      <text class="xd-s-sub" x="215" y="77" text-anchor="middle">持有令牌 a1，按周期续约</text>
      <rect class="xd-s-plain" x="340" y="60" width="260" height="26" rx="4" stroke-dasharray="5 4" />
      <text class="xd-s-sub" x="470" y="77" text-anchor="middle">停顿：GC、虚拟机挂起、网络隔离</text>
      <rect class="xd-s-box" x="600" y="60" width="120" height="26" rx="4" />
      <text class="xd-s-sub" x="660" y="77" text-anchor="middle">醒来，接着写</text>

      <!-- 锁存储 -->
      <rect class="xd-s-brand" x="90" y="140" width="290" height="26" rx="4" />
      <text class="xd-s-mono" x="235" y="157" text-anchor="middle">lock:settlement = a1</text>
      <line class="xd-s-line is-dash" x1="390" y1="124" x2="390" y2="182" />
      <text class="xd-s-accent" x="390" y="118" text-anchor="middle">租约到期</text>
      <rect class="xd-s-brand" x="400" y="140" width="190" height="26" rx="4" />
      <text class="xd-s-mono" x="495" y="157" text-anchor="middle">= b1</text>
      <text class="xd-s-sub" x="640" y="157" text-anchor="middle">已释放</text>

      <!-- 实例 B -->
      <rect class="xd-s-plain" x="200" y="220" width="200" height="26" rx="4" stroke-dasharray="5 4" />
      <text class="xd-s-sub" x="300" y="237" text-anchor="middle">等待获取</text>
      <rect class="xd-s-brand" x="400" y="220" width="190" height="26" rx="4" />
      <text class="xd-s-sub" x="495" y="237" text-anchor="middle">持有令牌 b1</text>

      <!-- 数据库 -->
      <rect class="xd-s-box" x="420" y="300" width="160" height="26" rx="4" />
      <text class="xd-s-sub" x="500" y="317" text-anchor="middle">B 条件写：戳 s1 → s2</text>
      <rect class="xd-s-plain" x="600" y="300" width="190" height="26" rx="4" stroke-dasharray="5 4" />
      <text class="xd-s-accent" x="695" y="317" text-anchor="middle">A 带旧戳 s1：冲突，拒绝</text>

      <!-- 交互 -->
      <line class="xd-s-line" x1="100" y1="86" x2="100" y2="136" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="106" y="116">获取</text>
      <line class="xd-s-line" x1="200" y1="86" x2="200" y2="136" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="206" y="116">续约</text>
      <line class="xd-s-line" x1="300" y1="86" x2="300" y2="136" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="306" y="116">续约</text>
      <line class="xd-s-line is-brand" x1="410" y1="220" x2="410" y2="170" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-sub" x="416" y="200">获取成功</text>
      <line class="xd-s-line is-brand" x1="470" y1="246" x2="470" y2="296" :marker-end="`url(#${arrowBrand})`" />
      <line class="xd-s-line is-dash" x1="660" y1="86" x2="660" y2="296" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="666" y="200">在途的写入</text>

      <!-- 时间轴 -->
      <line class="xd-s-line" x1="90" y1="360" x2="780" y2="360" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="780" y="378" text-anchor="end">时间</text>
    </svg>
  </XdFigure>
</template>
