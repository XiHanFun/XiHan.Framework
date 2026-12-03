<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 95, title: "MCP 客户端", sub: "编程助手 · 对话应用" },
  { x: 315, title: "POST /mcp", sub: "UseXiHan() · 入口校验" },
  { x: 535, title: "McpServer", sub: "JSON-RPC 2.0 · tool 表" },
  { x: 735, title: "内核管道", sub: "每个 tools/call 一次" },
];
</script>

<template>
  <XdFigure caption="MCP 的 Streamable HTTP 会话：一条 POST 一个答复，tools/list 来自登记表，每个 tools/call 以新上下文走完整管道，业务失败是 isError 结果" :min-width="860">
    <svg class="xd-svg" width="840" height="560" viewBox="0 0 840 560" role="img" aria-label="MCP 调用时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 88" y="8" width="176" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="550" />
      </g>

      <rect class="xd-s-plain" x="190" y="66" width="250" height="78" rx="6" />
      <text class="xd-s-text" x="200" y="84">凭据无效 401 · 未就绪 503</text>
      <text class="xd-s-text" x="200" y="102">Origin 不放行 403 · 非 JSON 415</text>
      <text class="xd-s-text" x="200" y="120">MCP-Protocol-Version 不符 400</text>
      <text class="xd-s-text" x="200" y="138">请求体超上限 413</text>

      <line class="xd-s-line" x1="95" y1="172" x2="531" y2="172" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="200" y="166" text-anchor="middle">initialize</text>
      <line class="xd-s-line is-dash" x1="535" y1="196" x2="99" y2="196" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="315" y="190" text-anchor="middle">protocolVersion 2025-06-18 · tools.listChanged=false</text>

      <line class="xd-s-line" x1="95" y1="232" x2="311" y2="232" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="200" y="226" text-anchor="middle">notifications/initialized</text>
      <line class="xd-s-line is-dash" x1="315" y1="252" x2="99" y2="252" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="200" y="268" text-anchor="middle">202，无正文</text>

      <line class="xd-s-line" x1="95" y1="300" x2="531" y2="300" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="200" y="294" text-anchor="middle">tools/list</text>
      <line class="xd-s-line is-dash" x1="535" y1="324" x2="99" y2="324" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="315" y="318" text-anchor="middle">name · title / description · Schema · annotations</text>

      <line class="xd-s-line is-brand" x1="95" y1="372" x2="531" y2="372" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="200" y="366" text-anchor="middle">tools/call orders_create</text>
      <line class="xd-s-line is-brand" x1="535" y1="398" x2="731" y2="398" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="635" y="392" text-anchor="middle">新上下文 · 新作用域</text>
      <text class="xd-s-sub" x="635" y="414" text-anchor="middle">来源 mcp / orders_create</text>
      <line class="xd-s-line is-dash" x1="735" y1="440" x2="539" y2="440" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="635" y="434" text-anchor="middle">Result</text>

      <line class="xd-s-line is-dash" x1="535" y1="476" x2="99" y2="476" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="315" y="470" text-anchor="middle">成功：content[0].text + structuredContent</text>
      <text class="xd-s-text" x="315" y="494" text-anchor="middle">失败：isError: true，文本「错误码: 文案」</text>
      <text class="xd-s-sub" x="315" y="516" text-anchor="middle">协议错误（-32600 / -32601 / -32602 / -32700）走 JSON-RPC error</text>
    </svg>
  </XdFigure>
</template>
