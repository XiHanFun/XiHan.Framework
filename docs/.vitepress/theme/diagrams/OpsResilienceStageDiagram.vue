<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="Resilience 阶段里先截止时间、再按操作的熔断、限流与并发，分区限流排在阶段末尾和 Authorize 开头；任一拒绝都不进入后续阶段" :min-width="940">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-box is-muted narrow">
          <span class="xd-title">Observe</span>
          <span class="xd-sub">审计、指标看到归因后的结果</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-group is-brand">
          <span class="xd-group-label">Resilience 阶段</span>
          <div class="xd-row is-top">
            <div class="xd-box">
              <span class="xd-title">DeadlineMiddleware</span>
              <span class="xd-sub">截止时间 → 取消</span>
              <span class="xd-sub">归因：超时 / 调用方取消</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand">
              <span class="xd-title">ResilienceMiddleware</span>
              <span class="xd-sub">只管操作调用，每个操作一份</span>
              <div class="xd-row order">
                <span class="xd-tag is-brand">熔断</span>
                <span class="xd-arrow short" />
                <span class="xd-tag is-brand">固定窗口限流</span>
                <span class="xd-arrow short" />
                <span class="xd-tag is-brand">并发上限</span>
              </div>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-muted">
              <span class="xd-title">RateLimitMiddleware</span>
              <span class="xd-sub">分区限流：操作、来源地址</span>
              <span class="xd-sub">缓存子系统，配了规则才有</span>
            </div>
          </div>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box narrow">
          <span class="xd-title">Authenticate</span>
          <span class="xd-sub">Tenant</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted narrow">
          <span class="xd-title">Authorize</span>
          <span class="xd-sub">开头：按主体、租户的分区限流</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box narrow">
          <span class="xd-title">… Handle</span>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-tag">超时 <code>KERNEL_TIMEOUT_001</code> · 504</span>
        <span class="xd-tag">取消 <code>KERNEL_CANCELLED_001</code> · 408</span>
        <span class="xd-tag">熔断 <code>KERNEL_UNAVAILABLE_004</code> · 503</span>
        <span class="xd-tag">限流 <code>KERNEL_UNAVAILABLE_002</code> · 429</span>
        <span class="xd-tag">并发 <code>KERNEL_UNAVAILABLE_003</code> · 503</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.narrow {
  max-width: 130px;
}

.order {
  margin-top: 6px;
  gap: 4px;
}

.short {
  width: 16px;
}
</style>
