<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const sdks = ["Go", "TypeScript", "Rust", "Java", "Python", "PHP"];
</script>

<template>
  <XdFigure caption="框架在生态里的位置：XiHan Spec 是契约，.NET 参考实现与六种语言的 SDK 都按它实现；BasicApp 的后端基于框架，前端基于 XiHan.UI 与四款设计器" :min-width="820">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted"><span class="xd-title">XiHan Spec</span><span class="xd-sub">RFC、术语表、清单 Schema、一致性向量</span></div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-box is-brand xd-fill"><span class="xd-title">XiHan Framework</span><span class="xd-sub">.NET 参考实现：微内核、子系统、协议适配器、宿主</span></div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">多语言 SDK：写进程外插件</span>
          <div class="xd-row">
            <span v-for="sdk in sdks" :key="sdk" class="xd-tag">{{ sdk }}</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-box xd-fill"><span class="xd-title">XiHan.BasicApp</span><span class="xd-sub">后端基于框架，前端基于 UI 与设计器</span></div>
        <span class="xd-arrow is-left" />
        <div class="xd-col xd-fill">
          <div class="xd-box is-muted"><span class="xd-title">XiHan.UI</span><span class="xd-sub">跨框架的视图组件</span></div>
          <div class="xd-box is-muted"><span class="xd-title">打印 · 流程 · 表单 · 报表设计器</span><span class="xd-sub">流程设计器自带工作流引擎的节点预设</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
