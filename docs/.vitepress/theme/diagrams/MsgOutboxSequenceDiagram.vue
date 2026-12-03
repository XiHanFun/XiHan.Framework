<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { title: "操作处理器", sub: "Handle 阶段" },
  { title: "工作单元", sub: "Transaction 阶段" },
  { title: "发件箱发布者", sub: "OutboxPublisher" },
  { title: "数据库", sub: "业务表 · 发件箱表" },
  { title: "投递循环", sub: "OutboxDispatcher" },
  { title: "代理", sub: "IMessageBroker" },
  { title: "死信重投", sub: "OutboxDeadLetters" },
];

// 第 i 条生命线的横坐标
const x = (index: number) => 62 + index * 116;

const messages = [
  { from: 0, to: 3, y: 95, label: "仓储写订单，聚合登记到工作单元", dash: false, brand: false },
  { from: 0, to: 1, y: 125, label: "处理器返回成功", dash: true, brand: false },
  { from: 1, to: 2, y: 155, label: "派发器映射成信封", dash: false, brand: false },
  { from: 2, to: 3, y: 185, label: "写 OutboxMessage 行", dash: false, brand: true },
  { from: 1, to: 3, y: 215, label: "提交：订单与发件箱行一起", dash: false, brand: true },
  { from: 4, to: 3, y: 290, label: "取到期的行", dash: false, brand: false },
  { from: 4, to: 5, y: 320, label: "PublishManyAsync", dash: false, brand: false },
  { from: 5, to: 4, y: 350, label: "逐项结果", dash: true, brand: false },
  { from: 4, to: 3, y: 380, label: "写回：已投递 / 退避 / 死信", dash: false, brand: false },
  { from: 6, to: 3, y: 435, label: "RedriveManyAsync：死信置回待投递，下一轮发出", dash: false, brand: false },
];
</script>

<template>
  <XdFigure caption="订单与发件箱行在同一个事务里提交；提交之后投递循环按轮把到期的行发到代理并写回结果，死信排除原因后经 OutboxDeadLetters 置回待投递" :min-width="830">
    <svg class="xd-svg" width="820" height="480" viewBox="0 0 820 480" role="img" aria-label="领域事件经发件箱投递的时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <template v-for="(lane, index) in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="x(index) - 55" y="8" width="110" height="44" rx="6" />
        <text class="xd-s-title" :x="x(index)" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub small" :x="x(index)" y="43" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="x(index)" y1="52" :x2="x(index)" y2="470" />
      </template>

      <rect class="xd-s-group" x="8" y="72" width="466" height="160" rx="6" />
      <text class="xd-s-accent" x="16" y="66">同一个数据库事务</text>

      <line class="xd-s-line is-dash" x1="8" y1="262" x2="812" y2="262" />
      <text class="xd-s-sub" x="410" y="256" text-anchor="middle">提交之后，后台每 PollInterval 跑一轮</text>

      <line class="xd-s-line is-dash" x1="8" y1="407" x2="812" y2="407" />
      <text class="xd-s-sub" x="410" y="401" text-anchor="middle">死信的原因排除之后</text>

      <template v-for="message in messages" :key="message.y">
        <line
          class="xd-s-line"
          :class="{ 'is-dash': message.dash, 'is-brand': message.brand }"
          :x1="x(message.from)"
          :y1="message.y"
          :x2="x(message.to) + (message.to > message.from ? -4 : 4)"
          :y2="message.y"
          :marker-end="`url(#${message.brand ? arrowBrand : arrow})`"
        />
        <text class="xd-s-text" :x="(x(message.from) + x(message.to)) / 2" :y="message.y - 6" text-anchor="middle">{{ message.label }}</text>
      </template>
    </svg>
  </XdFigure>
</template>

<style scoped>
.small {
  font-size: 11px;
}
</style>
