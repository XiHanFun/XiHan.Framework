<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const sdks = ["Go", "TypeScript", "Rust", "Java", "Python", "PHP"];
</script>

<template>
  <XdFigure caption="规范先写下语义、线上格式与一致性向量，各语言实现以子模块引用同一份规范，回放向量、通过同一套黑盒核对来证明自己符合" :min-width="820">
    <div class="xd-col">
      <div class="xd-group is-brand">
        <span class="xd-group-label">XiHan Spec：独立仓库 XiHanFun/framework-spec</span>
        <div class="xd-grid" style="--xd-cols: 4">
          <div class="xd-box">
            <span class="xd-title">RFC</span>
            <span class="xd-sub">rfcs/：先提案，再决策，再实现</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">规范性文本</span>
            <span class="xd-sub">conventions/ · manifest/ · plugin/ · protocol/ 等</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">一致性向量</span>
            <span class="xd-sub">conformance/vectors/：输入与期望输出的 JSON</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">一致性档</span>
            <span class="xd-sub">conformance/profiles.json：每档要回放什么、核对什么</span>
          </div>
        </div>
      </div>

      <div class="xd-row">
        <span class="xd-arrow is-down" />
        <span class="xd-note">以 git 子模块引用同一份规范 · 单元测试回放向量 · 插件跑 xihan plugin verify</span>
      </div>

      <div class="xd-row is-top">
        <div class="xd-box is-brand is-left dotnet">
          <span class="xd-title">.NET 参考实现：XiHan.Framework</span>
          <span class="xd-sub">认领 core、host、wasm、全部子系统档与远程 Provider 的适配器</span>
          <span class="xd-sub">宿主、能力求解、协议映射、打包只有它实现</span>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">各语言 SDK：framework-sdk-&lt;语言&gt;</span>
          <div class="xd-col">
            <div class="xd-row">
              <span v-for="sdk in sdks" :key="sdk" class="xd-tag is-brand">{{ sdk }}</span>
            </div>
            <span class="xd-sub">认领 core 与 plugin：原语、清单、调用上下文、管道、操作契约、进程外插件运行时</span>
            <span class="xd-sub">Go 另认领远程分布式缓存 Provider 的插件一侧</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.dotnet {
  width: 300px;
}
</style>
