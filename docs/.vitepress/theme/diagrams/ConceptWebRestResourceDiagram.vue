<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  {
    name: "集合 /orders",
    note: "一类资源的全体",
    items: [
      { route: "GET /orders", meaning: "列出订单", op: "orders.list" },
      { route: "POST /orders", meaning: "新建一张订单", op: "orders.create" },
    ],
  },
  {
    name: "实例 /orders/{id}",
    note: "集合里的一个成员",
    items: [
      { route: "GET /orders/{id}", meaning: "读取", op: "orders.get" },
      { route: "PUT /orders/{id}", meaning: "整体替换", op: "orders.update" },
      { route: "DELETE /orders/{id}", meaning: "删除", op: "orders.delete" },
    ],
  },
  {
    name: "自定义动作",
    note: "增删改查表达不了的业务动作",
    items: [
      { route: "POST /orders/{id}:cancel", meaning: "取消一张订单", op: "orders.cancel" },
      { route: "POST /orders:import", meaning: "对集合的动作", op: "orders.import" },
    ],
  },
];
</script>

<template>
  <XdFigure caption="以资源为中心建模：名词是路径，统一的方法表达动作，增删改查之外的业务动作写成冒号后缀的自定义动作；每行下方是框架里对应的操作 ID" :min-width="760">
    <div class="xd-row is-top">
      <div v-for="group in groups" :key="group.name" class="xd-group xd-fill">
        <span class="xd-group-label">{{ group.name }}：{{ group.note }}</span>
        <div class="xd-col">
          <div v-for="item in group.items" :key="item.route" class="xd-box is-left">
            <span class="xd-title"><code>{{ item.route }}</code></span>
            <span class="xd-sub">{{ item.meaning }} · <code>{{ item.op }}</code></span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
