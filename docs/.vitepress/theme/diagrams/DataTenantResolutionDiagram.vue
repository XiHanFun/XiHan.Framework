<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "按注册顺序问解析器", body: "ClaimTenantResolver → BaggageTenantResolver → 应用自己的解析器；第一个有值的生效", fail: "解析器的错误（如 MULTITENANCY_VALIDATION_004）" },
  { title: "都没有值：DefaultTenant", body: "仍没有：RequireTenant 为真即拒绝，否则以无租户继续", fail: "MULTITENANCY_VALIDATION_002" },
  { title: "校验租户 ID 文法", body: "^[a-z0-9][a-z0-9._-]{0,63}$，先校验再查存储", fail: "MULTITENANCY_VALIDATION_001" },
  { title: "核对 ITenantStore（ValidateAgainstStore）", body: "存在且启用；显示名随之带入", fail: "UNAVAILABLE_003 · NOTFOUND_001 · DENIED_001" },
  { title: "写入 SecurityContext.Tenant", body: "之后的阶段只读它：Authorize、Transaction、审计", fail: "" },
  { title: "有 ITenantShardResolver 时解析分片", body: "写进调用上下文（FindTenantShard）；共库租户没有分片", fail: "MULTITENANCY_UNAVAILABLE_002" },
];
</script>

<template>
  <XdFigure caption="Tenant 阶段在认证之后、授权之前把租户解析一次、核对一次，任一步失败即以结果结束调用；平台调用跳过解析、保持无租户" :min-width="780">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted stage">Authenticate</div>
        <span class="xd-arrow" />
        <div class="xd-box is-brand stage">Tenant</div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted stage">Authorize</div>
        <span class="xd-arrow" />
        <span class="xd-note">…</span>
        <span class="xd-arrow" />
        <div class="xd-box is-muted stage">Transaction</div>
        <span class="xd-note">用这个租户开工作单元</span>
      </div>
      <div class="xd-gap" />
      <div v-for="(step, index) in steps" :key="step.title" class="xd-row">
        <span class="xd-tag" :class="{ 'is-brand': index === 4 }">{{ index + 1 }}</span>
        <div class="xd-box is-left xd-fill" :class="{ 'is-brand': index === 4 }">
          <span class="xd-title">{{ step.title }}</span>
          <span class="xd-sub">{{ step.body }}</span>
        </div>
        <span class="xd-arrow" :class="{ hidden: !step.fail }" />
        <div class="xd-box is-muted fail" :class="{ hidden: !step.fail }">{{ step.fail || "-" }}</div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.stage {
  padding: 6px 10px;
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
}

.fail {
  width: 270px;
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
}

.hidden {
  visibility: hidden;
}
</style>
