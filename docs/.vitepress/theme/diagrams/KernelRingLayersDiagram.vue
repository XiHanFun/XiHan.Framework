<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rings = [
  { name: "Ring 6 组合包", body: "Profiles.Minimal · Profiles.Standard · Profiles.Full" },
  { name: "Ring 5 协议与插件", body: "Protocols.* · Plugins.InProcess · Plugins.OutOfProcess · Plugins.Wasm" },
  { name: "Ring 4 宿主", body: "Hosting.AspNetCore · Hosting.CommandLine" },
  { name: "Ring 3 实现", body: "<领域>.InMemory · <领域>.Database · Caching.Redis · Persistence.EntityFrameworkCore …" },
  { name: "Ring 2 抽象", body: "Domain · <领域>.Abstractions" },
  { name: "Ring 1 内核", body: "Kernel：清单、能力图谱、管道、生命周期" },
  { name: "Ring 0 原语层", body: "Primitives：Result、Error、InvocationContext、清单模型" },
];
</script>

<template>
  <XdFigure caption="包按环层组织，依赖只能指向更低的环；工具链在环层之外，可以引用任何一环" :min-width="640">
    <div class="xd-row is-top">
      <div class="xd-col xd-fill">
        <div v-for="(ring, index) in rings" :key="ring.name" class="xd-layer" :class="{ 'is-brand': index >= rings.length - 2 }">
          <span class="xd-layer-name">{{ ring.name }}</span>
          <span class="xd-layer-body">{{ ring.body }}</span>
        </div>
      </div>
      <div class="xd-col down">
        <span class="xd-note">依赖方向</span>
        <span class="xd-arrow is-down long" />
      </div>
      <div class="xd-group tools">
        <span class="xd-group-label">工具链</span>
        <div class="xd-col">
          <span class="xd-tag">Kernel.Analyzers</span>
          <span class="xd-tag">Kernel.Generators</span>
          <span class="xd-tag">Persistence.Generators</span>
          <span class="xd-tag">&lt;领域&gt;.Conformance</span>
          <span class="xd-tag">Testing</span>
          <span class="xd-tag">Cli</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.down {
  align-items: center;
  justify-content: center;
}

.long {
  height: 220px;
}

.tools {
  width: 190px;
}
</style>
