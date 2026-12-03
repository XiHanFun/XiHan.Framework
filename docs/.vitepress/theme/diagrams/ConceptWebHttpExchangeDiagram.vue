<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 90, title: "客户端", sub: "浏览器 · 移动端 · 其他服务" },
  { x: 290, title: "ASP.NET Core 宿主", sub: "Kestrel · UseXiHan()" },
  { x: 490, title: "内核管道", sub: "十一个阶段" },
  { x: 670, title: "操作", sub: "orders.create" },
];
</script>

<template>
  <XdFigure caption="一次 HTTP 调用：宿主把请求头翻译成调用上下文，管道先认证授权、再读请求体校验，操作只处理业务；成功写 201 与 JSON，失败写 Problem Details" :min-width="780">
    <svg class="xd-svg" width="760" height="400" viewBox="0 0 760 400" role="img" aria-label="HTTP 调用时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 80" y="10" width="160" height="46" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="30" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="47" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="56" :x2="lane.x" y2="390" />
      </g>

      <!-- 请求 -->
      <line class="xd-s-line" x1="90" y1="90" x2="286" y2="90" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="190" y="78" text-anchor="middle">POST /orders</text>
      <text class="xd-s-sub" x="190" y="106" text-anchor="middle">Authorization · Content-Type · Accept-Language</text>

      <line class="xd-s-line" x1="290" y1="140" x2="486" y2="140" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="390" y="132" text-anchor="middle">调用上下文</text>
      <text class="xd-s-sub" x="390" y="156" text-anchor="middle">trace · 凭据 · 区域 · 截止时间</text>

      <rect class="xd-s-plain" x="410" y="170" width="160" height="56" rx="4" />
      <text class="xd-s-sub" x="490" y="190" text-anchor="middle">Authenticate · Authorize</text>
      <text class="xd-s-sub" x="490" y="208" text-anchor="middle">Validate：读 JSON 请求体</text>
      <text class="xd-s-sub" x="490" y="222" text-anchor="middle">按 Schema 校验</text>

      <line class="xd-s-line is-brand" x1="490" y1="250" x2="666" y2="250" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-accent" x="580" y="242" text-anchor="middle">Handle：HandleAsync</text>

      <line class="xd-s-line is-dash" x1="670" y1="285" x2="494" y2="285" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="580" y="277" text-anchor="middle">Result&lt;OrderResponse&gt;</text>

      <!-- 响应 -->
      <line class="xd-s-line is-dash" x1="290" y1="330" x2="94" y2="330" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="490" y1="330" x2="294" y2="330" />
      <text class="xd-s-text" x="190" y="322" text-anchor="middle">成功：201 Created + JSON</text>
      <text class="xd-s-sub" x="190" y="348" text-anchor="middle">失败：按错误码映射 4xx / 5xx</text>
      <text class="xd-s-mono" x="190" y="366" text-anchor="middle">application/problem+json</text>
      <text class="xd-s-sub" x="390" y="322" text-anchor="middle">Egress：结果交回宿主</text>
    </svg>
  </XdFigure>
</template>
