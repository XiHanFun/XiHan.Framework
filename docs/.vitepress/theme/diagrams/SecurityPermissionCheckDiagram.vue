<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "主体已认证？", sub: "匿名直接不持有，不访问存储", branch: "否", outcome: "不持有" },
  { title: "IPermissionGrantStore.GetManyAsync", sub: "user:<id> 与全部 role:<name> 一次读出，范围按调用的租户取", branch: "读不到", outcome: "SECURITY_UNAVAILABLE_001（503）" },
  { title: "存储授予命中权限码或 *？", sub: "没命中才按登记顺序问 IPermissionGrantSource，任一命中即止", branch: "都没命中", outcome: "不持有（403）" },
  { title: "逐个 IPermissionFilter.AllowsAsync", sub: "按登记顺序，任一 false 即不持有，失败原样返回", branch: "false / 失败", outcome: "不持有（403）/ 503" },
];
</script>

<template>
  <XdFigure caption="PermissionChecker 的判定顺序：存储与来源只能加，过滤器只能减，任何一环读不到都是失败而不是不持有" :min-width="820">
    <div class="xd-col is-center">
      <template v-for="(step, index) in steps" :key="step.title">
        <div class="xd-row">
          <div class="xd-box step" :class="{ 'is-brand': index === 1 }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span class="xd-arrow-label">{{ step.branch }}<span class="xd-arrow is-long" /></span>
          <div class="xd-box is-muted outcome">{{ step.outcome }}</div>
        </div>
        <span class="xd-arrow is-down" />
      </template>
      <div class="xd-box is-brand">
        <span class="xd-title">持有</span>
        <span class="xd-sub">Result.Success(true)</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 430px;
}

.outcome {
  width: 220px;
  font-size: 12px;
}
</style>
