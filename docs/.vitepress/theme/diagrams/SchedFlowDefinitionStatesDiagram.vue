<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="定义每个版本是一条独立记录：草稿可改可删，发布后只读；新版本从最新版本复制成草稿，旧版本的状态不受影响" :min-width="800">
    <svg class="xd-svg" width="780" height="300" viewBox="0 0 780 300" role="img" aria-label="定义版本的状态">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <text class="xd-s-sub" x="20" y="96">CreateAsync</text>
      <text class="xd-s-sub" x="20" y="112">NewVersionAsync</text>
      <line class="xd-s-line is-brand" x1="20" y1="128" x2="96" y2="128" :marker-end="`url(#${arrowBrand})`" />

      <rect class="xd-s-brand" x="100" y="104" width="130" height="48" rx="24" />
      <text class="xd-s-mono" x="165" y="133" text-anchor="middle">Draft</text>

      <rect class="xd-s-brand" x="330" y="104" width="130" height="48" rx="24" />
      <text class="xd-s-mono" x="395" y="133" text-anchor="middle">Published</text>

      <rect class="xd-s-box" x="560" y="104" width="130" height="48" rx="24" />
      <text class="xd-s-mono" x="625" y="133" text-anchor="middle">Disabled</text>

      <rect class="xd-s-box" x="330" y="236" width="130" height="48" rx="24" />
      <text class="xd-s-mono" x="395" y="265" text-anchor="middle">Archived</text>

      <path class="xd-s-line" d="M140,104 C140,60 190,60 190,100" fill="none" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="165" y="52" text-anchor="middle">UpdateAsync</text>

      <line class="xd-s-line is-brand" x1="230" y1="128" x2="326" y2="128" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="278" y="120" text-anchor="middle">PublishAsync</text>
      <text class="xd-s-sub" x="278" y="146" text-anchor="middle">先校验</text>

      <line class="xd-s-line" x1="460" y1="128" x2="556" y2="128" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="508" y="120" text-anchor="middle">DisableAsync</text>

      <line class="xd-s-line is-dash" x1="165" y1="152" x2="340" y2="240" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="395" y1="152" x2="395" y2="232" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line is-dash" x1="625" y1="152" x2="452" y2="240" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="480" y="200">ArchiveAsync（任意状态）</text>

      <line class="xd-s-line" x1="120" y1="152" x2="80" y2="214" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="30" y="234">DeleteAsync</text>
      <text class="xd-s-sub" x="30" y="252">只删草稿</text>

      <text class="xd-s-sub" x="560" y="40">带 Start.Cron 的定义：</text>
      <text class="xd-s-sub" x="560" y="58">发布时排定时启动书签，</text>
      <text class="xd-s-sub" x="560" y="76">停用、归档、删除时删掉</text>
    </svg>
  </XdFigure>
</template>
