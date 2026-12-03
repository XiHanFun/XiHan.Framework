<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "收集清单", sub: "内核清单 xihan.kernel.core 在前，其后按 UseFeature 的顺序", codes: ["KERNEL_CAPABILITY_005"] },
  { title: "为每条 Requires 选提供者", sub: "指定 → 唯一的显式 Provider → 唯一的 default；可选依赖缺失记为 missing", codes: ["KERNEL_CAPABILITY_001", "KERNEL_CAPABILITY_003", "KERNEL_CAPABILITY_004"] },
  { title: "没人依赖的能力兜底选出", sub: "同一规则；选出的不算「被要求」", codes: ["KERNEL_CAPABILITY_001", "KERNEL_CAPABILITY_004"] },
  { title: "回填节点", sub: "SelectedCapabilities · IsRequestedFor · 一个都没选中即 shadowed", codes: [] },
  { title: "拓扑排序", sub: "被依赖者在前，同一层次保持输入顺序", codes: ["KERNEL_CAPABILITY_002"] },
];
</script>

<template>
  <XdFigure caption="能力图谱的求解：每一步的失败都在 Build() 里以 FrameworkException 抛出，进程不启动" :min-width="720">
    <div class="xd-col is-center">
      <template v-for="(step, index) in steps" :key="step.title">
        <div class="xd-row step-row">
          <div class="xd-box is-left step" :class="{ 'is-brand': index === 1 }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <div class="codes">
            <span v-for="code in step.codes" :key="code" class="xd-tag">{{ code }}</span>
          </div>
        </div>
        <span v-if="index < steps.length - 1" class="xd-arrow is-down" />
      </template>
      <span class="xd-arrow is-down" />
      <div class="xd-box is-muted">
        <span class="xd-title">ResolvedGraph</span>
        <span class="xd-sub">之后解析资源绑定、按拓扑顺序调用 Configure</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step-row {
  justify-content: flex-start;
  width: 660px;
}

.step {
  width: 420px;
}

.codes {
  display: flex;
  flex-direction: column;
  gap: 4px;
  align-items: flex-start;
  font-family: var(--vp-font-family-mono);
  font-size: 11px;
}
</style>
