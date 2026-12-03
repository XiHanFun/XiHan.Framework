<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="发件箱的一行从待投递出发：成功即已投递、过保留期删除；失败按退避回到待投递，用尽次数或解不开进死信，重投后再回到待投递" :min-width="790">
    <svg class="xd-svg" width="780" height="300" viewBox="0 0 780 300" role="img" aria-label="发件箱行的状态">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" x="10" y="100" width="150" height="56" rx="6" />
      <text class="xd-s-title" x="85" y="123" text-anchor="middle">随业务事务写入</text>
      <text class="xd-s-sub" x="85" y="142" text-anchor="middle">NextAttemptAt = 创建时间</text>

      <rect class="xd-s-plain" x="10" y="190" width="150" height="56" rx="6" stroke-dasharray="5 4" />
      <text class="xd-s-title" x="85" y="213" text-anchor="middle">排期中</text>
      <text class="xd-s-sub" x="85" y="232" text-anchor="middle">NotBefore 还没到</text>

      <rect class="xd-s-brand" x="220" y="100" width="150" height="56" rx="6" />
      <text class="xd-s-title" x="295" y="123" text-anchor="middle">待投递</text>
      <text class="xd-s-sub" x="295" y="142" text-anchor="middle">每轮按创建时间取</text>

      <rect class="xd-s-box" x="480" y="16" width="140" height="56" rx="6" />
      <text class="xd-s-title" x="550" y="39" text-anchor="middle">已投递</text>
      <text class="xd-s-mono" x="550" y="58" text-anchor="middle">DispatchedAt</text>

      <rect class="xd-s-plain" x="660" y="16" width="110" height="56" rx="6" stroke-dasharray="5 4" />
      <text class="xd-s-title" x="715" y="39" text-anchor="middle">删除</text>
      <text class="xd-s-sub" x="715" y="58" text-anchor="middle">过了保留期</text>

      <rect class="xd-s-box" x="480" y="100" width="140" height="56" rx="6" />
      <text class="xd-s-title" x="550" y="123" text-anchor="middle">退避中</text>
      <text class="xd-s-mono" x="550" y="142" text-anchor="middle">NextAttemptAt</text>

      <rect class="xd-s-box" x="480" y="190" width="140" height="56" rx="6" />
      <text class="xd-s-title" x="550" y="213" text-anchor="middle">死信</text>
      <text class="xd-s-mono" x="550" y="232" text-anchor="middle">DeadLetteredAt</text>

      <line class="xd-s-line" x1="160" y1="128" x2="216" y2="128" :marker-end="`url(#${arrow})`" />
      <path class="xd-s-line is-dash" d="M160,218 C190,218 190,150 216,150" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="196" y="196">到时</text>

      <path class="xd-s-line is-brand" d="M370,112 C420,112 430,44 476,44" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="400" y="66" text-anchor="middle">发布成功</text>
      <line class="xd-s-line" x1="620" y1="44" x2="656" y2="44" :marker-end="`url(#${arrow})`" />

      <line class="xd-s-line" x1="370" y1="122" x2="476" y2="122" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="423" y="116" text-anchor="middle">失败，未用尽</text>
      <line class="xd-s-line is-dash" x1="480" y1="138" x2="374" y2="138" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="427" y="153" text-anchor="middle">退避到期</text>

      <path class="xd-s-line" d="M370,148 C420,148 430,214 476,214" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="408" y="210" text-anchor="end">用尽次数或解不开</text>

      <path class="xd-s-line is-dash" d="M550,246 L550,276 L295,276 L295,160" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="422" y="292" text-anchor="middle">OutboxDeadLetters.RedriveManyAsync：Attempts 归零</text>
    </svg>
  </XdFigure>
</template>
