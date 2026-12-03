<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rules = [
  { title: "阶段", sub: "PipelineStage 的固定顺序，未知阶段 KERNEL_PIPELINE_002" },
  { title: "Placement", sub: "Beginning 在前，End 在后" },
  { title: "归属", sub: "清单 ID 或 app，按序数字典序" },
  { title: "登记顺序", sub: "同一归属内先登记的在前" },
  { title: "Before / After", sub: "稳定拓扑排序，只挪必要的相对位置" },
];

const example = [
  { placement: "Beginning", owner: "xihan.kernel.core", name: "DeadlineMiddleware" },
  { placement: "Beginning", owner: "xihan.kernel.core", name: "ResilienceMiddleware" },
  { placement: "End", owner: "app", name: "MaintenanceModeMiddleware" },
  { placement: "End", owner: "xihan.shop.quota", name: "QuotaMiddleware" },
];
</script>

<template>
  <XdFigure caption="同一阶段内的排序：前四条排出可复现的基准次序，次序约束最后生效；归属的字典序不表达依赖" :min-width="800">
    <div class="xd-row is-top">
      <div class="xd-col">
        <template v-for="(rule, index) in rules" :key="rule.title">
          <div class="xd-box is-left rule" :class="{ 'is-brand': index === rules.length - 1 }">
            <span class="xd-title">{{ rule.title }}</span>
            <span class="xd-sub">{{ rule.sub }}</span>
          </div>
          <span v-if="index < rules.length - 1" class="xd-arrow is-down center" />
        </template>
      </div>

      <div class="xd-group">
        <span class="xd-group-label">例：resilience 阶段的最终顺序</span>
        <table class="xd-table">
          <thead>
            <tr>
              <th>Placement</th>
              <th>归属</th>
              <th>中间件</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in example" :key="row.name">
              <td>{{ row.placement }}</td>
              <td><code>{{ row.owner }}</code></td>
              <td><code>{{ row.name }}</code></td>
            </tr>
          </tbody>
        </table>
        <p class="xd-note">内核的两个内置中间件同归属、同在开头，按登记顺序 Deadline 在前；<code>app</code> 与 <code>xihan.shop.quota</code> 同在末尾，按字典序 <code>app</code> 在前。要让 Quota 排在 Maintenance 之前，写 <code>Before&lt;QuotaMiddleware, MaintenanceModeMiddleware&gt;()</code></p>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.rule {
  width: 280px;
}

.center {
  align-self: center;
}
</style>
