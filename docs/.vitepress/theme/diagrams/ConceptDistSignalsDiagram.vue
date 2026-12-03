<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const signals = [
  { name: "追踪", body: "一次请求在各服务里经过的 Span 树，回答「慢在哪、错在哪」", sample: "xihan.invoke" },
  { name: "指标", body: "按时间聚合的数字，便宜、可长期保存，回答「有多少、多快、多少失败」", sample: "xihan.invocations · xihan.invocation.duration" },
  { name: "日志", body: "离散的事件记录，带 trace-id，回答「当时具体发生了什么」", sample: "ILogger · [LoggerMessage]" },
];
</script>

<template>
  <XdFigure caption="三类信号各管一件事，靠同一个 trace-id 互相跳转；上下文经 traceparent 跨进程传递，信号经 OTLP 交给 Collector 再分发到后端" :min-width="820">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box">
          <span class="xd-title">服务 A</span>
          <span class="xd-sub">HTTP 请求</span>
        </div>
        <div class="xd-arrow-label">
          <span><code>traceparent</code> 头</span>
          <span class="xd-arrow is-long" />
        </div>
        <div class="xd-box">
          <span class="xd-title">服务 B</span>
          <span class="xd-sub">同一个 trace-id</span>
        </div>
        <div class="xd-arrow-label">
          <span>信封扩展 <code>traceparent</code></span>
          <span class="xd-arrow is-long" />
        </div>
        <div class="xd-box">
          <span class="xd-title">消息处理器</span>
          <span class="xd-sub">接在发布方之后</span>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">每个进程都发出三类信号</span>
        <div class="xd-col">
          <div v-for="signal in signals" :key="signal.name" class="xd-layer is-brand">
            <span class="xd-layer-name">{{ signal.name }}</span>
            <span class="xd-layer-body">{{ signal.body }}</span>
            <span class="xd-tag"><code>{{ signal.sample }}</code></span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-brand">
          <span class="xd-title">OTLP 导出</span>
          <span class="xd-sub"><code>Observability.OpenTelemetry</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">OpenTelemetry Collector</span>
          <span class="xd-sub">批处理、尾部采样、转发</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted">
          <span class="xd-title">后端</span>
          <span class="xd-sub">链路、指标、日志各自的存储与界面</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
