<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="OTLP 导出器按显式开关、配置端点、标准环境变量的顺序决定是否启用；什么都没配就不导出，也不向本机空端口重试" :min-width="780">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-left question">
          <span class="xd-title">写了 <code>Otlp:Enabled</code>？</span>
        </div>
        <span class="xd-arrow-label"><span>是</span><span class="xd-arrow" /></span>
        <div class="xd-box is-left answer">
          <span class="xd-title">按它：<code>false</code> 一律不导出</span>
          <span class="xd-sub"><code>true</code> 时有端点用端点，没有端点按标准环境变量与默认端点</span>
        </div>
      </div>
      <span class="xd-arrow is-down left" />
      <div class="xd-row">
        <div class="xd-box is-left question">
          <span class="xd-title">配置了 <code>Otlp:Endpoint</code>？</span>
          <span class="xd-sub">绝对 URI</span>
        </div>
        <span class="xd-arrow-label"><span>是</span><span class="xd-arrow" /></span>
        <div class="xd-box is-brand is-left answer">
          <span class="xd-title">启用：端点 + <code>Otlp:Protocol</code></span>
          <span class="xd-sub">协议缺省 <code>Grpc</code>，可选 <code>HttpProtobuf</code>；一个导出器跨三类信号</span>
        </div>
      </div>
      <span class="xd-arrow is-down left" />
      <div class="xd-row">
        <div class="xd-box is-left question">
          <span class="xd-title">设置了 <code>OTEL_EXPORTER_OTLP_ENDPOINT</code>？</span>
        </div>
        <span class="xd-arrow-label"><span>是</span><span class="xd-arrow" /></span>
        <div class="xd-box is-brand is-left answer">
          <span class="xd-title">启用：端点与协议都按标准环境变量</span>
          <span class="xd-sub"><code>OTEL_EXPORTER_OTLP_PROTOCOL</code> 与默认端口</span>
        </div>
      </div>
      <span class="xd-arrow is-down left" />
      <div class="xd-row">
        <div class="xd-box is-muted is-left question">
          <span class="xd-title">都没有：不导出</span>
          <span class="xd-sub">信号照常产生，只是没有 OTLP 导出器</span>
        </div>
        <div class="xd-box is-muted is-left answer">
          <span class="xd-title">另外两条</span>
          <span class="xd-sub">只写 <code>Otlp:Protocol</code> 不写端点：装配失败</span>
          <span class="xd-sub"><code>Console = true</code>：三类信号再各接一个控制台导出器</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.question {
  width: 300px;
}

.answer {
  width: 380px;
}

.left {
  align-self: flex-start;
  margin-left: 140px;
}
</style>
