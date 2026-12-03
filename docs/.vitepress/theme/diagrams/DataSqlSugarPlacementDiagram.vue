<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rules = [
  { when: "实体带 SqlSugar 的 [Tenant(\"audit\")]", target: "audit", note: "客户端里没有这个连接 → PERSISTENCE_VALIDATION_004" },
  { when: "AddRepository<T, K>(connection: \"leases\")", target: "leases", note: "与 [Tenant] 指向不同连接 → PERSISTENCE_VALIDATION_004" },
  { when: "实现 IMultiTenant，且这次调用带租户分片", target: "shard", note: "共库租户与无租户的调用没有 shard 连接" },
  { when: "其余实体（租户目录、授予、发件箱等平台表）", target: "default", note: "根连接，绑定 db" },
];
</script>

<template>
  <XdFigure caption="SqlSugarConnectionSelector 按顺序判定每种实体落在客户端的哪个连接，第一条成立的规则生效，不成立时不回退到默认连接" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div v-for="(rule, index) in rules" :key="rule.target" class="xd-row rule">
          <span class="xd-tag" :class="{ 'is-brand': index === 2 }">{{ index + 1 }}</span>
          <div class="xd-box is-left xd-fill">
            <span class="xd-title mono">{{ rule.when }}</span>
            <span class="xd-sub">{{ rule.note }}</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box target" :class="{ 'is-brand': index === 2 }"><code>{{ rule.target }}</code></div>
        </div>
      </div>
      <div class="xd-group client">
        <span class="xd-group-label">本作用域的 ISqlSugarClient</span>
        <div class="xd-col">
          <div class="xd-box"><code>default</code><span class="xd-sub">根连接</span></div>
          <div class="xd-box"><code>leases</code> · <code>audit</code><span class="xd-sub">命名连接，排在默认连接之后</span></div>
          <div class="xd-box is-muted"><code>shard</code><span class="xd-sub">只在带分片的调用里存在</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.rule {
  justify-content: flex-start;
}

.mono {
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
  font-weight: 500;
}

.target {
  min-width: 80px;
}

.client {
  width: 210px;
}
</style>
