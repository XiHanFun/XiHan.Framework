<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 60, title: "调用方", sub: "应用代码" },
  { x: 180, title: "IAIChat", sub: "Scoped 服务" },
  { x: 305, title: "提示词与工具目录", sub: "Prompt · Tool" },
  { x: 425, title: "护栏", sub: "IAIGuardrail" },
  { x: 545, title: "Provider 目录", sub: "按名取客户端" },
  { x: 665, title: "IChatClient", sub: "模型" },
  { x: 785, title: "宿主管道", sub: "工具 = 操作" },
];
</script>

<template>
  <XdFigure caption="一次 CompleteAsync 的顺序：先渲染提示词、绑定工具、过输入护栏，再按名取模型客户端；工具调用经宿主完整管道，回复再过输出护栏" :min-width="860">
    <svg class="xd-svg" width="850" height="480" viewBox="0 0 850 480" role="img" aria-label="IAIChat 调用时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 56" y="8" width="112" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="470" />
      </g>

      <line class="xd-s-line is-brand" x1="60" y1="84" x2="176" y2="84" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="118" y="78" text-anchor="middle">CompleteAsync</text>

      <line class="xd-s-line" x1="180" y1="120" x2="301" y2="120" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="242" y="114" text-anchor="middle">渲染 Prompt</text>
      <text class="xd-s-sub" x="242" y="136" text-anchor="middle">成为第一条 System 消息</text>

      <line class="xd-s-line" x1="180" y1="160" x2="301" y2="160" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="242" y="154" text-anchor="middle">按名绑定 Tools</text>
      <text class="xd-s-sub" x="242" y="176" text-anchor="middle">带调用方的上下文</text>

      <line class="xd-s-line" x1="180" y1="202" x2="421" y2="202" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="305" y="196" text-anchor="middle">Input：检查 User 消息</text>

      <line class="xd-s-line" x1="180" y1="240" x2="541" y2="240" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="360" y="234" text-anchor="middle">ResolveChatClient(Provider)</text>

      <line class="xd-s-line is-brand" x1="180" y1="278" x2="661" y2="278" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="420" y="272" text-anchor="middle">GetResponseAsync（ProviderTimeout 计时）</text>

      <line class="xd-s-line" x1="665" y1="316" x2="781" y2="316" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="723" y="310" text-anchor="middle">模型要调工具</text>
      <text class="xd-s-sub" x="723" y="332" text-anchor="middle">新作用域 · 完整管道</text>

      <line class="xd-s-line is-dash" x1="785" y1="352" x2="669" y2="352" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="727" y="368" text-anchor="middle">JSON 结果或错误对象（可多轮）</text>

      <line class="xd-s-line is-dash" x1="665" y1="390" x2="184" y2="390" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="420" y="384" text-anchor="middle">ChatResponse</text>

      <line class="xd-s-line" x1="180" y1="420" x2="421" y2="420" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="305" y="414" text-anchor="middle">Output：检查回复消息</text>

      <line class="xd-s-line is-brand" x1="180" y1="452" x2="64" y2="452" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="122" y="446" text-anchor="middle">Result&lt;ChatResponse&gt;</text>
    </svg>
  </XdFigure>
</template>
