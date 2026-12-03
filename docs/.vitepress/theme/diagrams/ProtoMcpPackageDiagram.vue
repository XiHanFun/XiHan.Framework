<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两种传输把消息交给同一个 McpServer，tool 表跟随操作登记表变化，每个 tools/call 由传输给出的工厂建调用上下文" :min-width="860">
    <div class="xd-row">
      <div class="xd-col">
        <div class="xd-group">
          <span class="xd-group-label">Streamable HTTP</span>
          <div class="xd-box is-left">
            <span class="xd-title"><code>MapXiHanMcp(pattern)</code></span>
            <span class="xd-sub">POST，缺省 <code>/mcp</code>，经 <code>UseXiHan()</code></span>
            <span class="xd-sub">上下文取自请求头（<code>HttpInvocation</code>）</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">stdio</span>
          <div class="xd-box is-left">
            <span class="xd-title"><code>mcp</code> 命令 · <code>McpStdioTransport.RunAsync</code></span>
            <span class="xd-sub">每行一条消息，日志只写 stderr</span>
            <span class="xd-sub">上下文取自命令行选项（<code>CommandLineInvocation</code>）</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-brand">
        <span class="xd-title">McpServer</span>
        <span class="xd-sub">initialize · ping</span>
        <span class="xd-sub">tools/list · tools/call</span>
        <span class="xd-sub">其他方法 -32601</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">tool 表</span>
          <span class="xd-sub">名字：<code>Tools:&lt;操作 ID&gt;</code> 或 <code>{resource}_{verb}</code></span>
          <span class="xd-sub">Schema 与注解取自契约，标题描述取自消息目录</span>
        </div>
        <span class="xd-arrow is-up" />
        <div class="xd-box is-left">
          <span class="xd-title">OperationRegistry</span>
          <span class="xd-sub">变更令牌：插件加载、卸载后随即生效</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
