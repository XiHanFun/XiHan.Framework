<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  { id: "inv-1", tenant: "acme", amount: "120.00" },
  { id: "inv-2", tenant: "globex", amount: "88.00" },
  { id: "inv-3", tenant: "acme", amount: "45.50" },
  { id: "inv-4", tenant: "initech", amount: "300.00" },
];
</script>

<template>
  <XdFigure caption="实现 IMultiTenant 的实体按工作单元的租户自动过滤：acme 的调用只看得到、改得到 acme 的行，新增时 TenantId 由 Provider 写入" :min-width="700">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box is-brand">
          <span class="xd-title">调用：租户 acme</span>
          <span class="xd-sub">UnitOfWorkOptions.TenantId = "acme"</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left">
          <span class="xd-sub"><code>ListAsync(EntityQuery.All&lt;Invoice&gt;())</code></span>
          <span class="xd-sub">Provider 追加条件 <code>TenantId = 'acme'</code></span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <table class="xd-table invoices">
        <thead>
          <tr>
            <th>Id</th>
            <th>TenantId</th>
            <th>Amount</th>
            <th>acme 可见</th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="row in rows" :key="row.id">
            <td>{{ row.id }}</td>
            <td>{{ row.tenant }}</td>
            <td>{{ row.amount }}</td>
            <td><span :class="row.tenant === 'acme' ? 'xd-good' : 'xd-bad'">{{ row.tenant === "acme" ? "是" : "否" }}</span></td>
          </tr>
        </tbody>
      </table>
    </div>
  </XdFigure>
</template>

<style scoped>
.vp-doc .invoices {
  width: auto;
}
</style>
