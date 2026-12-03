<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="声明了 Expose.Ai 的操作在启动时成为工具；模型调用工具时，框架以调用方的身份新开作用域，走一次完整管道" :min-width="820">
    <div class="xd-col is-center">
      <div class="xd-row is-top">
        <div class="xd-box is-left">
          <span class="xd-title">操作登记表</span>
          <span class="xd-sub"><code>Expose.Ai</code> 的操作</span>
          <span class="xd-sub">跳过 <code>Stability.Internal</code></span>
        </div>
        <span class="xd-arrow-label">启动时<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-left">
          <span class="xd-title">IAIToolCatalog</span>
          <span class="xd-sub">名字：<code>XiHan:AI:Tools:&lt;操作 ID&gt;</code> 或 <code>Resource_Verb</code></span>
          <span class="xd-sub">参数：操作的请求 Schema</span>
          <span class="xd-sub">说明：<code>&lt;操作 ID&gt;.description</code> 消息键</span>
        </div>
        <span class="xd-arrow-label">Bind(调用方)<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-brand is-left">
          <span class="xd-title">OperationAIFunction</span>
          <span class="xd-sub">说明按调用方语言</span>
          <span class="xd-sub">记住调用方的上下文</span>
        </div>
        <span class="xd-arrow-label">放进 ChatOptions.Tools<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-left">
          <span class="xd-title">IChatClient</span>
          <span class="xd-sub">函数调用循环</span>
          <span class="xd-sub">（Provider 负责）</span>
        </div>
      </div>
      <span class="xd-arrow-label">模型发起调用<span class="xd-arrow is-down" /></span>
      <div class="xd-group">
        <span class="xd-group-label">OperationAIFunction.InvokeAsync</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">新的异步作用域</span>
            <span class="xd-sub">TraceId · Deadline · Baggage · 安全主体</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">完整管道</span>
            <span class="xd-sub">Authenticate → Authorize → Validate → … → Handle</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">交回模型</span>
            <span class="xd-sub">成功：响应 JSON（空载荷为 null）</span>
            <span class="xd-sub">失败：error + message</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
