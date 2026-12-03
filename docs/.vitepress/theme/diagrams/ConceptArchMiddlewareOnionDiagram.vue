<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="请求由外向内穿过每层中间件，响应由内向外原路返回；任何一层不调用下一步，里面的层与处理器就都不执行" :min-width="680">
    <svg class="xd-svg" width="660" height="290" viewBox="0 0 660 290" role="img" aria-label="中间件洋葱模型示意">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" x="90" y="10" width="560" height="250" rx="8" />
      <text class="xd-s-title" x="104" y="32">中间件 A</text>
      <rect class="xd-s-plain" x="150" y="44" width="440" height="182" rx="8" />
      <text class="xd-s-title" x="164" y="66">中间件 B</text>
      <rect class="xd-s-box" x="210" y="78" width="320" height="114" rx="8" />
      <text class="xd-s-title" x="224" y="100">中间件 C</text>
      <rect class="xd-s-brand" x="300" y="116" width="140" height="40" rx="6" />
      <text class="xd-s-title" x="370" y="141" text-anchor="middle">处理器</text>

      <text class="xd-s-accent" x="10" y="120">请求</text>
      <line class="xd-s-line is-brand" x1="10" y1="128" x2="296" y2="128" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-sub" x="10" y="168">响应</text>
      <line class="xd-s-line" x1="300" y1="146" x2="10" y2="146" :marker-end="`url(#${arrow})`" />

      <text class="xd-s-sub" x="370" y="180" text-anchor="middle">前置逻辑在调用下一步之前，后置逻辑在它返回之后</text>

      <path class="xd-s-line is-dash" d="M170,128 C170,205 120,240 10,240" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="182" y="246">B 写下结果直接返回：短路，C 与处理器都不执行</text>
    </svg>
  </XdFigure>
</template>
