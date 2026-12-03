<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="特性提供端点、处理器、后台队列与重放器，应用接上三个扩展点：每种回调一个接收方、任意个来源钩子、可替换的报文存储" :min-width="880">
    <div class="xd-row is-top">
      <div class="xd-group is-brand">
        <span class="xd-group-label">WebhooksProtocolFeature 提供</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title"><code>MapXiHanWebhooks(prefix)</code></span>
            <span class="xd-sub">GET / POST <code>{prefix}/{kind}/{**subpath}</code>，不经内核管道</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">处理器</span>
            <span class="xd-sub">验签 → 派发 → 以服务身份调用 → 回写结果</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">后台队列</span>
            <span class="xd-sub"><code>Defer</code> 用，进程内，<code>DeferredCapacity</code> 有上限</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title"><code>WebhookReplayer</code></span>
            <span class="xd-sub">按标识批量重放，逐项结果</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group">
        <span class="xd-group-label">应用接上的扩展点</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title"><code>IWebhookReceiver</code> × 每种回调</span>
            <span class="xd-sub"><code>AddWebhookReceiver&lt;T&gt;(kind)</code>，作用域服务</span>
            <span class="xd-sub">上限 · 处理方式 · 验签 · 派发 · 应答</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title"><code>IWebhookSourceFilter</code> × 任意个</span>
            <span class="xd-sub"><code>AddWebhookSourceFilter&lt;T&gt;()</code>，读请求体之前判定</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title"><code>IInboundWebhookStore</code> × 一个</span>
            <span class="xd-sub">缺省 <code>InMemoryInboundWebhookStore</code>（环形，<code>StoreCapacity</code>）</span>
            <span class="xd-sub">先于特性登记即替换成持久化实现</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
