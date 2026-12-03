<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="应用与外部系统之间的三条事件通道：入站 CloudEvents 进消息子系统，入站 Webhook 经接收方验签后调用操作，出站 Webhook 把主题上的消息推给对方" :min-width="860">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">外部系统</span>
          <span class="xd-sub">按 CloudEvents 格式推送</span>
        </div>
        <div class="xd-arrow-label">
          <span><code>POST /events</code></span>
          <span class="xd-arrow is-long" />
        </div>
        <div class="xd-box is-brand">
          <span class="xd-title">Protocols.CloudEvents 入站</span>
          <span class="xd-sub">识别内容模式 · 事件类型映射主题</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">消息子系统</span>
          <span class="xd-sub">IMessageHandler，或发到消息代理</span>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">第三方平台</span>
          <span class="xd-sub">支付通知、短信回执，格式各异</span>
        </div>
        <div class="xd-arrow-label">
          <span><code>/webhooks/{kind}</code></span>
          <span class="xd-arrow is-long" />
        </div>
        <div class="xd-box is-brand">
          <span class="xd-title">Protocols.Webhooks</span>
          <span class="xd-sub">存原始报文 · 接收方验签</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">操作</span>
          <span class="xd-sub">以服务身份经完整管道调用</span>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">接收方的服务</span>
          <span class="xd-sub">配置里登记的地址</span>
        </div>
        <div class="xd-arrow-label">
          <span>POST 信封</span>
          <span class="xd-arrow is-long is-left" />
        </div>
        <div class="xd-box is-brand">
          <span class="xd-title">CloudEventsWebhookPublisher</span>
          <span class="xd-sub">binary 或 structured 模式</span>
        </div>
        <span class="xd-arrow is-left" />
        <div class="xd-box">
          <span class="xd-title">主题上的消息</span>
          <span class="xd-sub">由消息处理器转发</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
