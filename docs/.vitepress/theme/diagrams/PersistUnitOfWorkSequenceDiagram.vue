<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 70, title: "Transaction 阶段", sub: "UnitOfWorkMiddleware" },
  { x: 200, title: "处理器", sub: "IOperation" },
  { x: 330, title: "仓储", sub: "IRepository" },
  { x: 460, title: "工作单元", sub: "IUnitOfWork" },
  { x: 590, title: "派发器", sub: "IDomainEventDispatcher" },
  { x: 720, title: "数据库", sub: "Provider 的连接" },
];

const messages = [
  { from: 0, to: 3, y: 85, label: "BeginAsync(TenantId, IsReadOnly)" },
  { from: 0, to: 1, y: 115, label: "执行处理器" },
  { from: 1, to: 2, y: 145, label: "FindAsync" },
  { from: 2, to: 5, y: 175, label: "SELECT：还没有事务" },
  { from: 1, to: 2, y: 205, label: "UpdateAsync" },
  { from: 2, to: 3, y: 235, label: "首次写入：开启事务", brand: true },
  { from: 3, to: 5, y: 265, label: "BEGIN", brand: true },
  { from: 2, to: 5, y: 295, label: "UPDATE（在事务里）" },
  { from: 2, to: 3, y: 325, label: "登记聚合 DomainEvents.Track" },
  { from: 1, to: 0, y: 355, label: "返回成功的 Result", dash: true },
  { from: 0, to: 4, y: 385, label: "DispatchAsync(待派发的聚合)", brand: true },
  { from: 0, to: 3, y: 415, label: "CommitAsync" },
  { from: 3, to: 5, y: 445, label: "COMMIT", brand: true },
];

function x2(message: { from: number; to: number }): number {
  const target = lanes[message.to].x;
  return message.to > message.from ? target - 4 : target + 4;
}
</script>

<template>
  <XdFigure caption="一次写调用的工作单元：开始时不开事务，第一次写入才开；处理器成功返回后先派发领域事件，再提交" :min-width="800">
    <svg class="xd-svg" width="790" height="530" viewBox="0 0 790 530" role="img" aria-label="工作单元时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <template v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 60" y="8" width="120" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="465" />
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
        <text
          class="xd-s-sub"
          :x="(lanes[message.from].x + lanes[message.to].x) / 2"
          :y="message.y - 6"
          text-anchor="middle"
        >{{ message.label }}</text>
      </template>

      <rect class="xd-s-group" x="10" y="478" width="770" height="40" rx="6" />
      <text class="xd-s-text" x="395" y="503" text-anchor="middle">处理器返回失败或抛出异常、派发失败：RollbackAsync，不派发、不提交；提交失败覆盖调用结果</text>
    </svg>
  </XdFigure>
</template>
