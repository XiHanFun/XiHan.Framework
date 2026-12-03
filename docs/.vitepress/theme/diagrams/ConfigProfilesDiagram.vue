<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

// focus 标出当前页讲的那一层，各组合包页共用这一张图
withDefaults(
  defineProps<{
    /** 要强调的组合包 */
    focus?: "minimal" | "standard" | "full";
  }>(),
  { focus: undefined },
);
</script>

<template>
  <XdFigure caption="组合包逐层包含：UseFullProfile 先调 UseStandardProfile，UseStandardProfile 先调 UseMinimalProfile" :min-width="820">
    <div class="xd-group" :class="{ 'is-brand': focus === 'full' }">
      <span class="xd-group-label">Profiles.Full · UseFullProfile()</span>
      <div class="xd-row is-top">
        <div class="xd-group xd-fill" :class="{ 'is-brand': focus === 'standard' }">
          <span class="xd-group-label">Profiles.Standard · UseStandardProfile()</span>
          <div class="xd-row is-top">
            <div class="xd-group xd-fill" :class="{ 'is-brand': focus === 'minimal' }">
              <span class="xd-group-label">Profiles.Minimal · UseMinimalProfile()</span>
              <div class="xd-col">
                <div class="xd-box is-left">
                  <span class="xd-title">只引用的包</span>
                  <span class="xd-tag">Primitives</span>
                  <span class="xd-tag">Kernel</span>
                  <span class="xd-tag">Hosting.AspNetCore</span>
                  <span class="xd-tag">Localization.Abstractions</span>
                </div>
                <div class="xd-box is-brand is-left">
                  <span class="xd-title">装配的特性</span>
                  <span class="xd-tag is-brand">InMemoryLocalization</span>
                </div>
              </div>
            </div>
            <div class="xd-col xd-fill">
              <div class="xd-box is-left">
                <span class="xd-title">只引用的包</span>
                <span class="xd-tag">Domain</span>
                <span class="xd-tag">Persistence、Caching、MultiTenancy、Security、Messaging 的 .Abstractions</span>
              </div>
              <div class="xd-box is-brand is-left">
                <span class="xd-title">装配的特性</span>
                <span class="xd-tag is-brand">InMemoryPersistence</span>
                <span class="xd-tag is-brand">InMemoryCaching</span>
                <span class="xd-tag is-brand">InMemoryMultiTenancy</span>
                <span class="xd-tag is-brand">InMemorySecurity</span>
                <span class="xd-tag is-brand">InMemoryMessaging</span>
              </div>
            </div>
          </div>
        </div>
        <div class="xd-col full-column">
          <div class="xd-box is-left">
            <span class="xd-title">只引用的包</span>
            <span class="xd-tag">Configuration.Abstractions</span>
            <span class="xd-tag">ObjectStorage、Scheduling、Auditing、Workflow 的 .Abstractions</span>
          </div>
          <div class="xd-box is-brand is-left">
            <span class="xd-title">装配的特性</span>
            <span class="xd-tag is-brand">FileSystemObjectStorage</span>
            <span class="xd-tag is-brand">InMemoryScheduling</span>
            <span class="xd-tag is-brand">InMemoryAuditing</span>
            <span class="xd-tag is-brand">InMemoryWorkflow</span>
            <span class="xd-tag is-brand">AITools</span>
            <span class="xd-tag is-brand">OpenTelemetryObservability</span>
            <span class="xd-tag is-brand">HostObservability</span>
            <span class="xd-tag is-brand">HttpProtocol</span>
            <span class="xd-tag is-brand">GrpcProtocol</span>
            <span class="xd-tag is-brand">McpProtocol</span>
            <span class="xd-tag is-brand">CloudEventsProtocol</span>
          </div>
        </div>
      </div>
    </div>
    <p class="xd-note">图中特性名省略了 <code>Feature</code> 后缀；装配的默认实现都可被同能力的显式 Provider 顶替</p>
  </XdFigure>
</template>

<style scoped>
.full-column {
  width: 260px;
}

.xd-box .xd-tag {
  white-space: normal;
}
</style>
