<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 95, title: "Shell / 脚本", sub: "stdout · stderr · $?" },
  { x: 310, title: "CommandLineRunner", sub: "解析与分发" },
  { x: 525, title: "invoke 命令", sub: "载荷与上下文" },
  { x: 735, title: "内核管道", sub: "IOperationInvoker" },
];
</script>

<template>
  <XdFigure caption="一条命令一次进程：参数解析成命令与选项，invoke 把选项拼成载荷与调用上下文走完整管道，结果写 stdout、失败写 stderr，退出码按错误 KIND 给出" :min-width="860">
    <svg class="xd-svg" width="840" height="560" viewBox="0 0 840 560" role="img" aria-label="命令行宿主调用时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 92" y="8" width="184" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="550" />
      </g>

      <line class="xd-s-line is-brand" x1="95" y1="88" x2="306" y2="88" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="200" y="82" text-anchor="middle">app orders create --name w</text>

      <rect class="xd-s-plain" x="320" y="102" width="270" height="78" rx="6" />
      <text class="xd-s-text" x="330" y="120">没有命令或只有 --help → 用法写 stderr，64</text>
      <text class="xd-s-text" x="330" y="138">命令名未登记、能与下一个参数拼成</text>
      <text class="xd-s-text" x="330" y="156">操作 ID → 当作 invoke orders.create</text>
      <text class="xd-s-text" x="330" y="174">都不是 → HOSTING_NOTFOUND_002，64</text>

      <line class="xd-s-line" x1="310" y1="208" x2="521" y2="208" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="415" y="202" text-anchor="middle">新作用域里执行命令</text>

      <rect class="xd-s-plain" x="400" y="222" width="250" height="114" rx="6" />
      <text class="xd-s-text" x="410" y="240">没暴露给命令行 → 3</text>
      <text class="xd-s-text" x="410" y="258">载荷：--json &gt; --data &gt; 字段选项</text>
      <text class="xd-s-text" x="410" y="276">上下文：--tenant --locale --timeout</text>
      <text class="xd-s-text" x="410" y="294">--authorization / XIHAN_AUTHORIZATION</text>
      <text class="xd-s-text" x="410" y="312">选项写错 → 用法错误，64</text>
      <text class="xd-s-text" x="410" y="330">弃用的操作 → stderr 一行提示</text>

      <line class="xd-s-line is-brand" x1="525" y1="366" x2="731" y2="366" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="630" y="360" text-anchor="middle">InvokeAsync</text>
      <text class="xd-s-sub" x="630" y="382" text-anchor="middle">来源 cli / orders.create</text>
      <line class="xd-s-line is-dash" x1="735" y1="412" x2="529" y2="412" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="630" y="406" text-anchor="middle">OperationResponse</text>

      <line class="xd-s-line" x1="525" y1="452" x2="99" y2="452" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="310" y="446" text-anchor="middle">成功：stdout 一行响应 JSON，退出码 0</text>
      <line class="xd-s-line" x1="525" y1="492" x2="99" y2="492" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="310" y="486" text-anchor="middle">{"code","detail","traceId"} → stderr</text>
      <text class="xd-s-sub" x="310" y="510" text-anchor="middle">退出码按错误 KIND：2 校验 · 3 不存在 · 4 拒绝 · 5 冲突 …</text>
    </svg>
  </XdFigure>
</template>
