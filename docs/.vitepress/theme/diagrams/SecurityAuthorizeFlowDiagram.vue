<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  {
    title: "收集授权要求",
    sub: "端点与路由组的约定 + RequireAuthorization 追加的 + 契约推导的一条（Permission 优先于 Policy），去重",
    branch: "一条都没有",
    outcome: "直接放行（仍看二次验证）",
  },
  {
    title: "PolicyCatalog.Find(策略名)",
    sub: "先找登记的 IPolicy；permission:<code> 且已登记时建 PermissionPolicy",
    branch: "找不到",
    outcome: "SECURITY_NOTFOUND_001",
  },
  {
    title: "IPolicy.EvaluateAsync(request)",
    sub: "AuthorizationRequest：安全上下文 · 策略名 · 资源名",
    branch: "失败 / 拒绝",
    outcome: "失败原样结束（如 503）· 拒绝带原因（401 / 403）",
  },
  {
    title: "契约的 StepUpMaxAge",
    sub: "全部要求满足之后才判定：未认证 → act 声明 → auth_time",
    branch: "不满足",
    outcome: "SECURITY_DENIED_001 / 008 / 007",
  },
];
</script>

<template>
  <XdFigure caption="Authorize 阶段逐条判定授权要求，任何一条找不到策略、无法判定或被拒绝都立即结束调用，全部满足后再看二次验证" :min-width="820">
    <div class="xd-col is-center">
      <template v-for="(step, index) in steps" :key="step.title">
        <div class="xd-row">
          <div class="xd-box step" :class="{ 'is-brand': index === 2 }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span class="xd-arrow-label">{{ step.branch }}<span class="xd-arrow is-long" /></span>
          <div class="xd-box is-muted outcome">{{ step.outcome }}</div>
        </div>
        <span class="xd-arrow is-down" />
      </template>
      <div class="xd-box is-brand">
        <span class="xd-title">放行到 Validate 阶段</span>
        <span class="xd-sub">处理器里不必再判权</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 420px;
}

.outcome {
  width: 230px;
  font-size: 12px;
}
</style>
