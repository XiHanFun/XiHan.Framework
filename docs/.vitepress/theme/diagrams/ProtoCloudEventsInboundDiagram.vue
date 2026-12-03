<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 95, title: "发送方", sub: "外部系统 · 事件网关" },
  { x: 315, title: "POST /events", sub: "UseXiHan() · 宿主加的权限" },
  { x: 535, title: "HTTP 绑定与主题", sub: "CloudEventsHttpBinding · Topics" },
  { x: 740, title: "消息子系统", sub: "派发器 / 发布者" },
];
</script>

<template>
  <XdFigure caption="入站 CloudEvents：先认证与授权投递者，再识别内容模式、把整批事件的类型解析成主题，最后派发给处理器或发布到消息代理" :min-width="860">
    <svg class="xd-svg" width="840" height="500" viewBox="0 0 840 500" role="img" aria-label="CloudEvents 入站时序">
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
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="490" />
      </g>

      <line class="xd-s-line is-brand" x1="95" y1="90" x2="311" y2="90" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="200" y="84" text-anchor="middle">ce-* 头 / cloudevents+json</text>
      <text class="xd-s-sub" x="200" y="106" text-anchor="middle">Authorization: 服务账号的凭据</text>

      <rect class="xd-s-plain" x="200" y="122" width="230" height="40" rx="6" />
      <text class="xd-s-text" x="210" y="140">凭据无效 401 · 无权限 403</text>
      <text class="xd-s-text" x="210" y="156">未就绪 503</text>

      <line class="xd-s-line" x1="315" y1="190" x2="531" y2="190" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="425" y="184" text-anchor="middle">ReadAsync：识别内容模式</text>

      <rect class="xd-s-plain" x="430" y="206" width="210" height="96" rx="6" />
      <text class="xd-s-text" x="440" y="224">structured / batch / binary</text>
      <text class="xd-s-text" x="440" y="242">都不是 → 400（_008）</text>
      <text class="xd-s-text" x="440" y="260">体积、批量、信封不合格 → 400</text>
      <text class="xd-s-text" x="440" y="278">整批类型 → 主题，任一不成</text>
      <text class="xd-s-text" x="440" y="294">→ 400（_009），一个都不处理</text>

      <line class="xd-s-line is-brand" x1="535" y1="336" x2="736" y2="336" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="635" y="330" text-anchor="middle">Inbound = Dispatch</text>
      <text class="xd-s-sub" x="635" y="352" text-anchor="middle">逐个：竞争订阅、广播订阅各一次</text>

      <line class="xd-s-line" x1="535" y1="388" x2="736" y2="388" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="635" y="382" text-anchor="middle">Inbound = Publish</text>
      <text class="xd-s-sub" x="635" y="404" text-anchor="middle">按主题分组 PublishManyAsync</text>

      <line class="xd-s-line is-dash" x1="740" y1="440" x2="99" y2="440" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="420" y="434" text-anchor="middle">全部成功 202；第一个失败按 KIND 写 Problem Details</text>
      <text class="xd-s-sub" x="420" y="458" text-anchor="middle">派发模式下主题没有处理器 → 404（PROTOCOLS_NOTFOUND_003）</text>
    </svg>
  </XdFigure>
</template>
