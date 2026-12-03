<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="SqlSugar 工作单元在第一次写入时才开事务，之后首次碰到的连接再补开；提交逐连接进行，是顺序提交而不是两阶段提交" :min-width="760">
    <svg class="xd-svg" width="740" height="300" viewBox="0 0 740 300" role="img" aria-label="多连接事务时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <!-- 生命线 -->
      <rect class="xd-s-brand" x="20" y="10" width="140" height="36" rx="6" />
      <text class="xd-s-title" x="90" y="33" text-anchor="middle">SqlSugarUnitOfWork</text>
      <rect class="xd-s-box" x="260" y="10" width="120" height="36" rx="6" />
      <text class="xd-s-mono" x="320" y="33" text-anchor="middle">default</text>
      <rect class="xd-s-box" x="430" y="10" width="120" height="36" rx="6" />
      <text class="xd-s-mono" x="490" y="33" text-anchor="middle">shard</text>
      <rect class="xd-s-box" x="600" y="10" width="120" height="36" rx="6" />
      <text class="xd-s-mono" x="660" y="33" text-anchor="middle">leases</text>
      <line class="xd-s-line is-dash" x1="90" y1="46" x2="90" y2="290" />
      <line class="xd-s-line is-dash" x1="320" y1="46" x2="320" y2="290" />
      <line class="xd-s-line is-dash" x1="490" y1="46" x2="490" y2="290" />
      <line class="xd-s-line is-dash" x1="660" y1="46" x2="660" y2="290" />

      <!-- 只读 -->
      <line class="xd-s-line" x1="90" y1="70" x2="316" y2="70" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="200" y="64" text-anchor="middle">读取：不开事务</text>

      <!-- 第一次写入 -->
      <line class="xd-s-line is-brand" x1="90" y1="110" x2="316" y2="110" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-accent" x="200" y="104" text-anchor="middle">第一次写入：开事务</text>
      <text class="xd-s-sub" x="200" y="124" text-anchor="middle">默认连接与已经取用过的连接</text>

      <!-- 后续首次取用的连接补开 -->
      <line class="xd-s-line is-brand" x1="90" y1="160" x2="486" y2="160" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-accent" x="290" y="154" text-anchor="middle">之后首次取用分片连接：补开事务</text>

      <text class="xd-s-sub" x="660" y="170" text-anchor="middle">没被碰到</text>
      <text class="xd-s-sub" x="660" y="186" text-anchor="middle">不开事务、不被锁</text>

      <!-- 提交 -->
      <line class="xd-s-line" x1="90" y1="225" x2="316" y2="225" :marker-end="`url(#${arrow})`" />
      <line class="xd-s-line" x1="90" y1="225" x2="486" y2="225" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="290" y="217" text-anchor="middle">提交：开了事务的连接逐个提交</text>
      <text class="xd-s-sub" x="290" y="250" text-anchor="middle">后一个连接提交失败时，先提交的已经生效</text>
      <text class="xd-s-sub" x="290" y="268" text-anchor="middle">要严格原子的写入放在同一个库</text>
    </svg>
  </XdFigure>
</template>
