<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内核只经 .NET 自带的 ActivitySource、Meter 与 ILogger 发出信号，OpenTelemetry 包订阅同名的源与仪表、采样后交给导出器" :min-width="900">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box is-muted">
          <span class="xd-title">一次调用</span>
          <span class="xd-sub">任意入口进入管道</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">ObserveMiddleware</span>
          <span class="xd-sub">Observe 阶段开头</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group">
        <span class="xd-group-label">内核发出（源与仪表名 XiHan.Framework）</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">Span <code>xihan.invoke</code></span>
            <span class="xd-sub">标签 <code>xihan.outcome</code>、<code>xihan.operation</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">计数器 <code>xihan.invocations</code></span>
            <span class="xd-sub">直方图 <code>xihan.invocation.duration</code>（ms）</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">日志 <code>ILogger</code></span>
            <span class="xd-sub">框架与应用的 <code>[LoggerMessage]</code></span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">Observability.OpenTelemetry</span>
        <div class="xd-col">
          <div class="xd-box">
            <span class="xd-title">订阅</span>
            <span class="xd-sub">缺省源与仪表 + <code>Sources</code> / <code>Meters</code></span>
          </div>
          <div class="xd-box">
            <span class="xd-title">采样</span>
            <span class="xd-sub"><code>ParentBased(TraceIdRatio)</code></span>
          </div>
          <div class="xd-box">
            <span class="xd-title">资源属性</span>
            <span class="xd-sub"><code>service.name</code> · <code>service.version</code> · <code>service.instance.id</code></span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box">
          <span class="xd-title">OTLP 导出器</span>
          <span class="xd-sub">gRPC 4317 · HTTP 4318</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">控制台导出器</span>
          <span class="xd-sub"><code>Console = true</code>，开发用</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-muted">
          <span class="xd-title">Collector / 后端</span>
          <span class="xd-sub">链路 · 指标 · 日志</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
