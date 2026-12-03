<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  { method: "GET", safe: true, idempotent: true, body: "不带", use: "get、list，以及声明只读且只有标量字段的自定义动词" },
  { method: "POST", safe: false, idempotent: false, body: "带", use: "create、其他自定义动词，以及带嵌套对象的 get / list / delete" },
  { method: "PUT", safe: false, idempotent: true, body: "带", use: "update" },
  { method: "DELETE", safe: false, idempotent: true, body: "一般不带", use: "delete" },
  { method: "PATCH", safe: false, idempotent: null, body: "带", use: "不推导，只能在路由覆盖里显式指定" },
  { method: "HEAD / OPTIONS", safe: true, idempotent: true, body: "不带", use: "不推导" },
];
</script>

<template>
  <XdFigure caption="常用 HTTP 方法的语义，以及框架从操作 ID 推导路由时把哪些动词映射到哪个方法" :min-width="720">
    <table class="xd-table">
      <thead>
        <tr>
          <th>方法</th>
          <th>安全</th>
          <th>幂等</th>
          <th>请求体</th>
          <th>框架推导时用于</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.method">
          <td><code>{{ row.method }}</code></td>
          <td :class="row.safe ? 'xd-good' : 'xd-bad'">{{ row.safe ? "是" : "否" }}</td>
          <td :class="row.idempotent === null ? 'xd-mid' : row.idempotent ? 'xd-good' : 'xd-bad'">{{ row.idempotent === null ? "不保证" : row.idempotent ? "是" : "否" }}</td>
          <td>{{ row.body }}</td>
          <td class="use">{{ row.use }}</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>

<style scoped>
.xd-table td.use {
  text-align: left;
}
</style>
