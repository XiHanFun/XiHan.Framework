<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const flow = [
  { title: "Order.Pay()", sub: "检查不变量，记录 OrderPaid" },
  { title: "仓储写入", sub: "聚合登记到工作单元" },
  { title: "Transaction 阶段", sub: "提交之前派发事件" },
  { title: "主题 orders", sub: "CloudEvents 信封" },
  { title: "别的上下文", sub: "在自己的事务里处理" },
];
</script>

<template>
  <XdFigure caption="聚合是一致性边界：边界内的对象随聚合根一起改、一起存，聚合之间只按标识引用，状态变化以领域事件告知外部" :min-width="760">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">订单聚合：一次事务只改它自己</span>
          <div class="xd-col">
            <div class="xd-box is-brand">
              <span class="xd-title">Order · 聚合根</span>
              <span class="xd-sub"><code>{{ "IAggregateRoot<Guid>" }}</code> · 对外唯一入口</span>
            </div>
            <div class="xd-row">
              <div class="xd-box xd-fill">
                <span class="xd-title">OrderLine · 实体</span>
                <span class="xd-sub">有标识，只经 Order 修改</span>
              </div>
              <div class="xd-box xd-fill">
                <span class="xd-title">Money · 值对象</span>
                <span class="xd-sub">按值相等，不可变</span>
              </div>
            </div>
          </div>
        </div>
        <div class="xd-arrow-label link">
          <span>按标识引用</span>
          <span class="xd-arrow is-long" />
          <code>CustomerId</code>
        </div>
        <div class="xd-group customer">
          <span class="xd-group-label">客户聚合</span>
          <div class="xd-box is-brand">
            <span class="xd-title">Customer · 聚合根</span>
            <span class="xd-sub">自己的事务、自己的仓储</span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <template v-for="(step, index) in flow" :key="step.title">
          <div class="xd-box step" :class="{ 'is-brand': index === 2 }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span v-if="index < flow.length - 1" class="xd-arrow" />
        </template>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.link {
  align-self: center;
}

.customer {
  width: 190px;
}

.step {
  min-width: 112px;
}
</style>
