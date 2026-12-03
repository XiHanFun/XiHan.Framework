<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

// 自上而下：上层建在下层之上；brand 标出插件一侧的模块
const layers = [
  { name: "plugin", body: "Plugin · run · Host（host_of）· Hooks · JsonLogHandler · load_catalog（extra plugin）", rfc: "RFC-0017", brand: true },
  { name: "operation", body: "Contract · Registry · Invoker · invoke_typed", rfc: "RFC-0011" },
  { name: "pipeline", body: "Builder · func · Placement", rfc: "RFC-0004" },
  { name: "invocation", body: "Context · Cancellation", rfc: "RFC-0003" },
  { name: "manifest", body: "Manifest · read · read_file · write", rfc: "RFC-0002" },
  { name: "primitives", body: "Error · Result · Maybe · FrameworkError · Catalog", rfc: "RFC-0001 · RFC-0010" },
];
</script>

<template>
  <XdFigure caption="Python SDK 的模块自上而下分层，每层标出它实现的 RFC；插件运行时经 xihan.plugin.v1 与 .NET 宿主通信" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <span class="xd-note">包 xihan-framework，导入名 xihan_framework</span>
        <div v-for="layer in layers" :key="layer.name" class="xd-layer" :class="{ 'is-brand': layer.brand }">
          <span class="xd-layer-name"><code>{{ layer.name }}</code></span>
          <span class="xd-layer-body">{{ layer.body }}<span class="rfc">{{ layer.rfc }}</span></span>
        </div>
      </div>
      <div class="xd-col is-center link">
        <span class="xd-arrow-label">xihan.plugin.v1</span>
        <span class="xd-arrow is-long" />
        <span class="xd-arrow-label">gRPC · 会话令牌</span>
      </div>
      <div class="xd-box host">
        <span class="xd-title">.NET 宿主</span>
        <span class="xd-sub">Plugins.OutOfProcess 加载插件，代理操作经宿主的完整管道</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.link {
  margin-top: 36px;
}

.host {
  width: 170px;
  margin-top: 24px;
}

.rfc {
  margin-left: 8px;
  font-size: 12px;
  color: var(--vp-c-text-3);
}
</style>
