<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="每个操作一台三态熔断器：连续失败打开，到期放一次试探，试探的结论决定关闭还是重新打开" :min-width="700">
    <svg class="xd-svg" width="680" height="340" viewBox="0 0 680 340" role="img" aria-label="熔断器状态转换">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <text class="xd-s-sub" x="110" y="88" text-anchor="middle">成功：连续失败清零</text>
      <rect class="xd-s-box" x="30" y="100" width="160" height="64" rx="8" />
      <text class="xd-s-title" x="110" y="127" text-anchor="middle">Closed 关闭</text>
      <text class="xd-s-sub" x="110" y="147" text-anchor="middle">放行，统计连续失败</text>

      <text class="xd-s-mono" x="570" y="88" text-anchor="middle">KERNEL_UNAVAILABLE_004</text>
      <rect class="xd-s-brand" x="490" y="100" width="160" height="64" rx="8" />
      <text class="xd-s-title" x="570" y="127" text-anchor="middle">Open 打开</text>
      <text class="xd-s-sub" x="570" y="147" text-anchor="middle">拒绝，给出剩余秒数</text>

      <rect class="xd-s-plain" x="260" y="220" width="160" height="64" rx="8" />
      <text class="xd-s-title" x="340" y="247" text-anchor="middle">HalfOpen 半开</text>
      <text class="xd-s-sub" x="340" y="267" text-anchor="middle">只放一次试探</text>
      <text class="xd-s-sub" x="340" y="306" text-anchor="middle">试探在途时，其余调用照样拒绝</text>
      <text class="xd-s-sub" x="340" y="326" text-anchor="middle">试探被限流、并发挡下，或下游返回 KERNEL_UNAVAILABLE_002：让出名额</text>

      <path class="xd-s-line is-brand" d="M190,118 C300,50 380,50 486,118" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-accent" x="340" y="46" text-anchor="middle">连续失败达到 FailureThreshold</text>

      <path class="xd-s-line" d="M600,164 C600,240 520,262 424,258" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="476" y="292">BreakSeconds 到期后的第一个调用</text>

      <path class="xd-s-line is-brand" d="M410,220 C450,190 480,175 502,167" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-accent" x="455" y="214">试探失败</text>

      <path class="xd-s-line" d="M256,252 C170,252 110,230 110,168" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="160" y="276" text-anchor="middle">试探成功</text>
    </svg>
  </XdFigure>
</template>
