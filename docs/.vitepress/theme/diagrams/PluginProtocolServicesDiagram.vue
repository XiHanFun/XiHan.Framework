<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const pluginRpcs = ["Handshake", "Configure", "Start", "Stop", "Health", "WatchHealth", "Invoke", "InvokeStream", "HandleEvent"];
const hostRpcs = ["Invoke", "Publish"];
</script>

<template>
  <XdFigure caption="协议 xihan.plugin.v1 两个方向各一个服务；本包放两个宿主共用的协议常量、端点文法、错误码与生成的消息类型" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">宿主进程</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">Plugins.OutOfProcess</span>
            <span class="xd-sub">载体：本机 gRPC</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">Plugins.Wasm</span>
            <span class="xd-sub">载体：导出函数 + proto3 JSON</span>
          </div>
          <div class="xd-box is-brand is-left">
            <span class="xd-title">Plugins.Protocol</span>
            <span class="xd-sub"><code>PluginProtocol</code> · <code>PluginEndpoint</code></span>
            <span class="xd-sub"><code>PluginErrors</code> · <code>PluginMessages</code></span>
            <span class="xd-sub">生成的消息与桩（internal）</span>
          </div>
        </div>
      </div>
      <div class="xd-col">
        <span class="xd-arrow-label"><code>service Plugin</code>：宿主调插件<span class="xd-arrow is-long is-brand" /></span>
        <div class="xd-row">
          <span v-for="rpc in pluginRpcs" :key="rpc" class="xd-tag is-brand">{{ rpc }}</span>
        </div>
        <div class="xd-gap" />
        <span class="xd-arrow-label"><code>service Host</code>：插件回调宿主<span class="xd-arrow is-long is-left" /></span>
        <div class="xd-row">
          <span v-for="rpc in hostRpcs" :key="rpc" class="xd-tag">{{ rpc }}</span>
        </div>
        <div class="xd-note">每次 RPC 带元数据 <code>xihan-plugin-session</code>；业务失败在响应的 <code>Status</code> 里，宿主以 gRPC 状态拒绝回调时尾部元数据 <code>xihan-error-code</code> 带框架错误码</div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">插件</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">语言 SDK</span>
            <span class="xd-sub">Go · TypeScript · Rust · Java · Python · PHP</span>
          </div>
          <div class="xd-box is-left is-muted">
            <span class="xd-title">手写服务端</span>
            <span class="xd-sub">从 <code>plugin.proto</code> 生成桩</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
