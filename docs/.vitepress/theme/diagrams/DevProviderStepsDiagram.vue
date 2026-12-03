<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "实现抽象接口", sub: "只依赖 <领域>.Abstractions" },
  { title: "写特性与清单", sub: "Kind / Role = Provider，Provides 能力 ID" },
  { title: "只配置被选中的", sub: "context.Node.IsSelectedFor(能力)" },
  { title: "消息目录 · 健康 · AOT", sub: "Localization/<区域>.json · IHealthContributor" },
  { title: "通过一致性套件", sub: "继承 <领域>.Conformance 基类" },
  { title: "应用装配", sub: "UseFeature<T>() + XiHan:<领域> 配置" },
];
</script>

<template>
  <XdFigure caption="写一个 Provider 的六步：契约来自抽象包，清单让内核在能力求解时选中它，一致性套件证明它与默认实现语义一致" :min-width="900">
    <div class="xd-col is-center">
      <div class="xd-row">
        <template v-for="(step, index) in steps" :key="step.title">
          <div class="xd-box step" :class="{ 'is-brand': index === 2 || index === 4 }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span v-if="index < steps.length - 1" class="xd-arrow" />
        </template>
      </div>
      <div class="xd-row">
        <span class="xd-note">选择规则：AppBuilder.UseProvider 指定 → XiHan:Providers:&lt;能力 ID&gt; 指定 → 唯一的非 default 实现 → 唯一的 default 实现</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  min-width: 118px;
}
</style>
