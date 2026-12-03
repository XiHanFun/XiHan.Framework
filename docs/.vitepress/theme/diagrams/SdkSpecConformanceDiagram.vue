<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const spec = ["RFC 与规范用语", "术语表与命名约定", "清单 Schema", "协议映射", "插件协议 plugin.proto"];
const sdks = ["Go", "TypeScript", "Rust", "Java", "Python", "PHP"];
</script>

<template>
  <XdFigure caption="规范写下语义，一致性档与向量把语义变成可执行的检查；.NET 参考实现与六个 SDK 回放同一份向量、插件经同一个黑盒运行器验收" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group spec">
        <span class="xd-group-label">XiHan Spec（framework-spec）</span>
        <div class="xd-col">
          <div v-for="item in spec" :key="item" class="xd-box is-left">{{ item }}</div>
        </div>
      </div>

      <div class="xd-col is-center link">
        <span class="xd-arrow-label">落成检查</span>
        <span class="xd-arrow" />
      </div>

      <div class="xd-group is-brand conformance">
        <span class="xd-group-label">conformance/</span>
        <div class="xd-col">
          <div class="xd-box is-brand is-left">
            <span class="xd-title"><code>profiles.json</code></span>
            <span class="xd-sub">一致性档：每档要回放的向量与运行器子命令</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title"><code>vectors/</code></span>
            <span class="xd-sub">数据驱动的 JSON 向量，期望值由程序算出、不手算</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title"><code>xihan-conformance</code></span>
            <span class="xd-sub">黑盒运行器，以宿主身份启动任意语言的插件</span>
          </div>
        </div>
      </div>

      <div class="xd-col is-center link">
        <span class="xd-arrow-label">回放与验收</span>
        <span class="xd-arrow" />
      </div>

      <div class="xd-col impls">
        <div class="xd-box is-brand">
          <span class="xd-title">.NET 参考实现</span>
          <span class="xd-sub">XiHan.Framework：认领 <code>plugin</code> 之外的全部档</span>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">六个 SDK：认领 core 与 plugin</span>
          <div class="xd-grid" style="--xd-cols: 3">
            <div v-for="sdk in sdks" :key="sdk" class="xd-box sdk">{{ sdk }}</div>
          </div>
        </div>
        <span class="xd-note">Go 另认领 provider:caching.distributed@1（插件一侧）</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.spec {
  width: 190px;
}

.conformance {
  width: 250px;
}

.link {
  align-self: center;
}

.impls {
  width: 250px;
}

.sdk {
  padding: 6px 4px;
  font-size: 12px;
}
</style>
