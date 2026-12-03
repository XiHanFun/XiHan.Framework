<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 105, title: "转发处理器", sub: "IMessageHandler" },
  { x: 345, title: "CloudEventsWebhookPublisher", sub: "Webhooks:<主题>" },
  { x: 585, title: "命名 HttpClient", sub: "出站地址策略" },
  { x: 765, title: "接收方", sub: "第三方 HTTP 端点" },
];
</script>

<template>
  <XdFigure caption="出站 Webhook：处理器把信封交给发布者，发布者按主题找地址、按配置的内容模式写成 HTTP 请求，结果回到处理器决定是否重试" :min-width="880">
    <svg class="xd-svg" width="860" height="430" viewBox="0 0 860 430" role="img" aria-label="CloudEvents 出站 Webhook 时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 100" y="8" width="200" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="420" />
      </g>

      <line class="xd-s-line is-brand" x1="105" y1="90" x2="341" y2="90" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="225" y="84" text-anchor="middle">PublishAsync(topic, envelope)</text>

      <rect class="xd-s-plain" x="230" y="108" width="240" height="78" rx="6" />
      <text class="xd-s-text" x="240" y="126">没配地址 → PROTOCOLS_NOTFOUND_004</text>
      <text class="xd-s-text" x="240" y="146">Binary：ce-* 头 + 数据体</text>
      <text class="xd-s-text" x="240" y="164">Structured：cloudevents+json</text>
      <text class="xd-s-text" x="240" y="182">写不出的信封在这里抛出</text>

      <line class="xd-s-line" x1="345" y1="214" x2="581" y2="214" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="465" y="208" text-anchor="middle">SendAsync（只读响应头）</text>

      <line class="xd-s-line is-brand" x1="585" y1="248" x2="761" y2="248" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="675" y="242" text-anchor="middle">POST 地址</text>
      <text class="xd-s-sub" x="675" y="264" text-anchor="middle">连接与重定向都过策略</text>

      <line class="xd-s-line is-dash" x1="765" y1="298" x2="349" y2="298" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="555" y="292" text-anchor="middle">2xx 成功 · 其余 PROTOCOLS_UNAVAILABLE_001</text>
      <text class="xd-s-sub" x="555" y="314" text-anchor="middle">连不上或被策略拒绝 → PROTOCOLS_UNAVAILABLE_002</text>

      <line class="xd-s-line is-dash" x1="345" y1="350" x2="109" y2="350" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="225" y="344" text-anchor="middle">Result</text>
      <text class="xd-s-sub" x="225" y="368" text-anchor="middle">失败 → 消息按订阅的重试规则再投</text>
      <text class="xd-s-sub" x="225" y="386" text-anchor="middle">用尽后进死信</text>
    </svg>
  </XdFigure>
</template>
