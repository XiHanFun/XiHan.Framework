<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三个组合包逐层嵌套：Full 含 Standard，Standard 含 Minimal；在选中的组合包之上，再按暴露方式加协议适配器、按外部设施加 Provider、按开发需要加开发期依赖" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-group is-brand xd-fill">
        <span class="xd-group-label">Profiles.Full：UseFullProfile()</span>
        <div class="xd-col">
          <div class="xd-group">
            <span class="xd-group-label">Profiles.Standard：UseStandardProfile()</span>
            <div class="xd-col">
              <div class="xd-group">
                <span class="xd-group-label">Profiles.Minimal：UseMinimalProfile()</span>
                <div class="xd-row tags">
                  <span class="xd-tag">Primitives</span>
                  <span class="xd-tag">Kernel</span>
                  <span class="xd-tag">Hosting.AspNetCore</span>
                  <span class="xd-tag">Localization.InMemory</span>
                </div>
              </div>
              <div class="xd-row tags">
                <span class="xd-tag">Domain</span>
                <span class="xd-tag">Persistence.InMemory</span>
                <span class="xd-tag">Caching.InMemory</span>
                <span class="xd-tag">MultiTenancy.InMemory</span>
                <span class="xd-tag">Security.InMemory</span>
                <span class="xd-tag">Messaging.InMemory</span>
              </div>
            </div>
          </div>
          <div class="xd-row tags">
            <span class="xd-tag">ObjectStorage.FileSystem</span>
            <span class="xd-tag">Scheduling.InMemory</span>
            <span class="xd-tag">Auditing.InMemory</span>
            <span class="xd-tag">Workflow.InMemory</span>
            <span class="xd-tag">AI.Abstractions</span>
          </div>
          <div class="xd-row tags">
            <span class="xd-tag">Observability.OpenTelemetry</span>
            <span class="xd-tag">Observability.Host</span>
            <span class="xd-tag is-brand">Protocols.Http</span>
            <span class="xd-tag is-brand">Protocols.Grpc</span>
            <span class="xd-tag is-brand">Protocols.Mcp</span>
            <span class="xd-tag is-brand">Protocols.CloudEvents</span>
          </div>
        </div>
      </div>
      <div class="xd-col add">
        <div class="xd-box is-left"><span class="xd-title">+ 协议适配器</span><span class="xd-sub">Minimal 与 Standard 不含，按暴露方式加</span></div>
        <div class="xd-box is-left"><span class="xd-title">+ Provider</span><span class="xd-sub">按外部设施加，UseFeature 后默认实现让位</span></div>
        <div class="xd-box is-left is-muted"><span class="xd-title">+ 开发期依赖</span><span class="xd-sub">源生成器、分析器、一致性套件、测试宿主</span></div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.tags {
  flex-wrap: wrap;
  justify-content: flex-start;
}

.add {
  width: 230px;
}
</style>
