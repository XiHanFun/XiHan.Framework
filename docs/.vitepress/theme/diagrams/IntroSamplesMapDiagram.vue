<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="示例分三组：三个应用宿主演示同一套框架在 Web、命令行与 Kubernetes 上的用法；插件示例覆盖进程内、进程外与 Wasm 三种隔离级别；CacheGoPlugin 演示用别的语言实现一个 Provider" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group is-brand xd-fill">
        <span class="xd-group-label">应用宿主</span>
        <div class="xd-col">
          <div class="xd-box"><span class="xd-title">SimpleApp</span><span class="xd-sub">Standard · HTTP、gRPC、MCP、CloudEvents · AOT 冒烟</span></div>
          <div class="xd-box"><span class="xd-title">SimpleCli</span><span class="xd-sub">Minimal · 命令行命令与 MCP stdio</span></div>
          <div class="xd-box"><span class="xd-title">KubernetesApp</span><span class="xd-sub">Full · 探针、停机、热更新、Lease 选举</span></div>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">插件：三种隔离级别</span>
        <div class="xd-col">
          <div class="xd-box"><span class="xd-title">SamplePlugin</span><span class="xd-sub">进程内 · .NET · 私有容器与权限自检</span></div>
          <div class="xd-row">
            <div class="xd-box"><span class="xd-title">EchoPlugin</span><span class="xd-sub">进程外 · .NET</span></div>
            <div class="xd-box"><span class="xd-title">EchoGoPlugin</span><span class="xd-sub">进程外 · Go SDK</span></div>
          </div>
          <div class="xd-box"><span class="xd-title">EchoWasmPlugin</span><span class="xd-sub">Wasm 沙箱 · Rust</span></div>
        </div>
      </div>
      <div class="xd-group remote">
        <span class="xd-group-label">别的语言写 Provider</span>
        <div class="xd-col">
          <div class="xd-box"><span class="xd-title">CacheGoPlugin</span><span class="xd-sub">Go 实现 caching.distributed</span></div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted"><span class="xd-title">Caching.Remote</span><span class="xd-sub">接成 ICacheStore 等，过缓存一致性套件</span></div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.remote {
  width: 220px;
}
</style>
