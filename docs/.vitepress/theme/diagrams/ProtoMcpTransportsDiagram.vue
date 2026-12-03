<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两种传输共用同一个 McpServer 与 tool 表，差别在入口、凭据与消息的分界" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>Streamable HTTP（<code>MapXiHanMcp()</code>）</th>
          <th>stdio（命令行宿主的 <code>mcp</code> 命令）</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>适合</td>
          <td>远程服务、多用户共享一个服务端</td>
          <td>客户端在本机以子进程启动的工具</td>
        </tr>
        <tr>
          <td>消息分界</td>
          <td>一条 <code>POST</code> 一条消息、一个答复；通知回 202</td>
          <td>stdin / stdout 每行一条；stdin 关闭即结束会话</td>
        </tr>
        <tr>
          <td>凭据</td>
          <td>每个请求的 <code>Authorization</code> 头，外层先认证，无效即 401</td>
          <td>整个会话一份：<code>--authorization</code> 或 <code>XIHAN_AUTHORIZATION</code>，每个 <code>tools/call</code> 里认证</td>
        </tr>
        <tr>
          <td>大小上限</td>
          <td><code>MaxRequestBodyBytes</code>，超过 413</td>
          <td><code>MaxStdioLineBytes</code>，超过的一行丢弃、答复 -32700、会话继续</td>
        </tr>
        <tr>
          <td>入口检查</td>
          <td><code>Origin</code>、<code>Content-Type</code>、<code>MCP-Protocol-Version</code>、请求体大小</td>
          <td>逐行严格按 UTF-8 解码，与控制台代码页无关</td>
        </tr>
        <tr>
          <td>调用来源</td>
          <td><code>mcp</code> + tool 名，远端地址与 User-Agent 沿用外层请求</td>
          <td><code>mcp</code> + tool 名</td>
        </tr>
        <tr>
          <td>不支持</td>
          <td colspan="2"><span class="xd-bad">SSE 流、会话 ID、服务端通知、resources、prompts</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
