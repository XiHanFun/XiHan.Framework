<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "Authenticate", sub: "令牌或 ApiKey 带租户声明", brand: false },
  { title: "Tenant 阶段", sub: "解析 → 校验文法 → 查目录 → 解析分片", brand: true },
  { title: "Authorize", sub: "租户专属的授予生效", brand: false },
  { title: "Transaction 阶段", sub: "按租户开工作单元", brand: true },
  { title: "仓储", sub: "写入填租户列，查询只见本租户", brand: false },
];
</script>

<template>
  <XdFigure caption="租户在每次调用里解析一次、核对一次，写进安全上下文；工作单元与仓储据此过滤数据，配了分片的租户连到自己的库" :min-width="880">
    <div class="xd-col">
      <div class="xd-row">
        <template v-for="(step, index) in steps" :key="step.title">
          <div class="xd-box step" :class="{ 'is-brand': step.brand }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span v-if="index < steps.length - 1" class="xd-arrow" />
        </template>
      </div>
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">租户从哪来</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">网络入站</span>
              <span class="xd-sub">只认认证得到的租户声明，不收调用方自报的 <code>xihan.tenant</code></span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">进程内</span>
              <span class="xd-sub">消息信封的 <code>xihantenant</code>、作业与工作流发起时的租户、命令行 <code>--tenant</code></span>
            </div>
          </div>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">数据落在哪</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">共库租户</span>
              <span class="xd-sub">默认库，按 <code>TenantId</code> 列隔离</span>
            </div>
            <div class="xd-box is-left is-brand">
              <span class="xd-title">分片租户</span>
              <span class="xd-sub">多租户实体进租户库，平台表的落点随持久化 Provider</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  min-width: 130px;
}
</style>
