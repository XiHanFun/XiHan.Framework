<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "取载荷", sub: "协议绑定的 JSON；类型化调用有 Schema 时编码一次", fail: "KERNEL_VALIDATION_001" },
  { title: "Schema 校验", sub: "按编译期生成的请求 Schema", fail: "KERNEL_VALIDATION_003" },
  { title: "解码", sub: "JSON → 请求对象，记入上下文", fail: "KERNEL_VALIDATION_001" },
  { title: "自校验", sub: "请求实现 IValidatableObject 时调用 Validate", fail: "KERNEL_VALIDATION_004" },
];
</script>

<template>
  <XdFigure caption="Validate 阶段开头的 ValidationMiddleware 依次取载荷、按 Schema 校验、解码、自校验；任一步失败都以 VALIDATION 结束，不进入后面的阶段" :min-width="880">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-box is-muted entry">
          <span class="xd-title">Authorize 已放行</span>
          <span class="xd-sub">HTTP · gRPC · MCP · 命令行 · 类型化调用</span>
        </div>
        <span class="xd-arrow" />
        <template v-for="(step, index) in steps" :key="step.title">
          <div class="xd-col is-center step">
            <div class="xd-box is-brand">
              <span class="xd-title">{{ step.title }}</span>
              <span class="xd-sub">{{ step.sub }}</span>
            </div>
            <span class="xd-arrow is-down" />
            <span class="xd-tag">{{ step.fail }}</span>
          </div>
          <span v-if="index < steps.length - 1" class="xd-arrow" />
        </template>
        <span class="xd-arrow" />
        <div class="xd-box entry">
          <span class="xd-title">Idempotency → Transaction → Handle</span>
          <span class="xd-sub"><code>HandleAsync</code> 拿到的一定是合法请求</span>
        </div>
      </div>
      <span class="xd-note">向下的箭头是失败出口：调用以该错误码结束，HTTP 上是 400；003 与 004 另带字段级 errors</span>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 150px;
}

.entry {
  width: 140px;
}
</style>
