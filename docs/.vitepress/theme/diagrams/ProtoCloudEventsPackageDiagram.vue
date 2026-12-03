<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="入站与出站共用一份 HTTP 绑定：入站把请求读成信封交给消息子系统，出站把信封写成请求推给第三方" :min-width="900">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">入站（MapXiHanCloudEvents）</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">POST /events</span>
            <span class="xd-sub">经 <code>UseXiHan()</code>；权限由宿主加</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title"><code>Topics:&lt;事件类型&gt;</code></span>
            <span class="xd-sub">类型 → 主题；<code>AcceptUnmappedTypes</code> 缺省关</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">Dispatch</span>
              <span class="xd-sub"><code>MessageDispatcher</code></span>
            </div>
            <div class="xd-box">
              <span class="xd-title">Publish</span>
              <span class="xd-sub"><code>IMessagePublisher</code></span>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-col is-center">
        <div class="xd-box is-brand">
          <span class="xd-title">CloudEventsHttpBinding</span>
          <span class="xd-sub"><code>ModeOf</code> · <code>ReadAsync</code></span>
          <span class="xd-sub"><code>Write</code> · <code>WriteBatch</code></span>
          <span class="xd-sub">头值编码 / 解码</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">MessageEnvelope</span>
          <span class="xd-sub">CloudEvents 1.0 信封</span>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">出站（CloudEventsWebhookPublisher）</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title"><code>PublishAsync</code> · <code>PublishManyAsync</code></span>
            <span class="xd-sub">单条 <code>Outbound</code> 模式，多条一次 batch</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title"><code>Webhooks:&lt;主题&gt;</code></span>
            <span class="xd-sub">绝对的 http / https 地址</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left">
            <span class="xd-title">命名 HttpClient</span>
            <span class="xd-sub"><code>xihan.protocols.cloudevents</code>，过出站地址策略</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
