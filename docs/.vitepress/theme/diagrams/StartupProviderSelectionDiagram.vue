<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="业务特性只声明要 persistence.relational@1；同一能力有显式 Provider 时，role: default 的默认实现让位、不装配" :min-width="640">
    <svg class="xd-svg" width="600" height="230" viewBox="0 0 600 230" role="img" aria-label="Provider 选择示意">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" x="10" y="85" width="150" height="60" rx="6" />
      <text class="xd-s-title" x="85" y="110" text-anchor="middle">OrdersFeature</text>
      <text class="xd-s-sub" x="85" y="130" text-anchor="middle">Requires</text>

      <rect class="xd-s-brand" x="215" y="90" width="170" height="50" rx="25" />
      <text class="xd-s-mono" x="300" y="120" text-anchor="middle">persistence.relational@1</text>

      <rect class="xd-s-brand" x="430" y="20" width="160" height="60" rx="6" />
      <text class="xd-s-title" x="510" y="45" text-anchor="middle">EntityFrameworkCore</text>
      <text class="xd-s-sub" x="510" y="65" text-anchor="middle">显式 Provider · 选中</text>

      <rect class="xd-s-plain" x="430" y="150" width="160" height="60" rx="6" stroke-dasharray="5 4" />
      <text class="xd-s-text" x="510" y="175" text-anchor="middle">Persistence.InMemory</text>
      <text class="xd-s-sub" x="510" y="195" text-anchor="middle">role: default · 让位</text>

      <line class="xd-s-line" x1="160" y1="115" x2="211" y2="115" :marker-end="`url(#${arrow})`" />
      <path class="xd-s-line is-brand" d="M385,105 C410,90 405,55 426,52" :marker-end="`url(#${arrowBrand})`" />
      <path class="xd-s-line is-dash" d="M385,125 C410,140 405,175 426,178" :marker-end="`url(#${arrow})`" />
    </svg>
  </XdFigure>
</template>
