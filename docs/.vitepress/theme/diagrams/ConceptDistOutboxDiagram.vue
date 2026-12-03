<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 80, title: "写操作", sub: "Transaction 阶段" },
  { x: 240, title: "数据库", sub: "业务表 · 发件箱表" },
  { x: 400, title: "投递循环", sub: "OutboxDispatcher" },
  { x: 560, title: "消息代理", sub: "IMessageBroker" },
  { x: 720, title: "消费方", sub: "IMessageHandler" },
];

const messages = [
  { from: 0, to: 1, y: 90, label: "业务行 + 发件箱行（同一事务）", brand: true },
  { from: 0, to: 1, y: 120, label: "COMMIT", brand: true },
  { from: 2, to: 1, y: 155, label: "取到期的行" },
  { from: 2, to: 3, y: 185, label: "PublishManyAsync", brand: true },
  { from: 3, to: 2, y: 215, label: "确认", dash: true },
  { from: 2, to: 1, y: 245, label: "记 DispatchedAt 并提交" },
  { from: 3, to: 4, y: 285, label: "投递，第 n 次尝试", brand: true },
  { from: 4, to: 1, y: 315, label: "查已处理 → 业务写入 + 记一行" },
  { from: 4, to: 3, y: 345, label: "成功即确认", dash: true },
];

function x2(message: { from: number; to: number }): number {
  const target = lanes[message.to].x;
  return message.to > message.from ? target - 4 : target + 4;
}
</script>

<template>
  <XdFigure caption="发件箱把发消息变成写一行数据，与业务写入一起提交；投递与消费两段都可能重来，所以消费方按事件标识去重" :min-width="820">
    <svg class="xd-svg" width="800" height="450" viewBox="0 0 800 450" role="img" aria-label="事务性发件箱与幂等消费时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <template v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 66" y="8" width="132" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="365" />
      </template>

      <template v-for="message in messages" :key="message.y">
        <line
          class="xd-s-line"
          :class="{ 'is-brand': message.brand, 'is-dash': message.dash }"
          :x1="lanes[message.from].x"
          :y1="message.y"
          :x2="x2(message)"
          :y2="message.y"
          :marker-end="`url(#${message.brand ? arrowBrand : arrow})`"
        />
        <text class="xd-s-sub" :x="(lanes[message.from].x + lanes[message.to].x) / 2" :y="message.y - 6" text-anchor="middle">{{ message.label }}</text>
      </template>

      <rect class="xd-s-group" x="10" y="378" width="780" height="62" rx="6" />
      <text class="xd-s-text" x="400" y="403" text-anchor="middle">发布之后、记 DispatchedAt 之前崩溃：下一轮重发；消费方写完、确认之前崩溃：代理重投</text>
      <text class="xd-s-text" x="400" y="427" text-anchor="middle">发布失败按退避重试，用尽进发件箱死信；处理失败重试到上限，竞争订阅进代理的死信</text>
    </svg>
  </XdFigure>
</template>
