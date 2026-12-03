<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="分区限流在管道里判定两处：不用身份的规则在 Resilience 阶段末尾、认证之前，用到租户或主体的规则在 Authorize 阶段开头、授权之前" :min-width="860">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted"><span class="xd-title">Ingress</span></div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">Observe</span></div>
        <span class="xd-arrow" />
        <div class="xd-group is-brand">
          <span class="xd-group-label">Resilience</span>
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">ResilienceMiddleware</span>
              <span class="xd-sub">内核：按操作、本实例</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand">
              <span class="xd-title">RateLimitMiddleware</span>
              <span class="xd-sub">末尾：operation · address · 无维度</span>
            </div>
          </div>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">Authenticate</span></div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">Tenant</span></div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-group is-brand">
          <span class="xd-group-label">Authorize</span>
          <div class="xd-row">
            <div class="xd-box is-brand">
              <span class="xd-title">IdentityRateLimitMiddleware</span>
              <span class="xd-sub">开头：用到 tenant · principal</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">授权判定</span>
              <span class="xd-sub">被限流的调用不再查权限</span>
            </div>
          </div>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">Validate</span></div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">Idempotency</span></div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">Transaction</span></div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted"><span class="xd-title">Handle</span></div>
      </div>
      <div class="xd-row">
        <span class="xd-note">同一位置的规则按名字的序数次序逐条各取 1 个许可；第一条不放行即以 KERNEL_UNAVAILABLE_002 结束（HTTP 429 + Retry-After），已取走的许可不退还</span>
      </div>
    </div>
  </XdFigure>
</template>
