<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个 AI 编程工具可以同时连两种 MCP 服务：框架知识库只读、离线、按版本钉住；应用的端点调用你自己的操作，走完整内核管道" :min-width="860">
    <div class="xd-row">
      <div class="xd-box is-brand">
        <span class="xd-title">AI 编程工具</span>
        <span class="xd-sub">MCP 客户端</span>
      </div>
      <div class="xd-col">
        <div class="xd-row">
          <span class="xd-arrow is-long"><span class="xd-arrow-label">stdio</span></span>
          <div class="xd-group">
            <span class="xd-group-label">框架知识库：xihan mcp</span>
            <div class="xd-row">
              <div class="xd-box is-left">
                <span class="xd-title">dnx XiHan.Framework.Cli@&lt;版本&gt; --yes -- mcp</span>
                <span class="xd-sub">xihan_framework_info · xihan_framework_config · xihan_framework_search</span>
                <span class="xd-sub">数据嵌在工具里：包与特性清单、配置键索引、文档全文</span>
              </div>
              <div class="xd-col">
                <span class="xd-tag is-brand">只读</span>
                <span class="xd-tag">不需要应用在运行</span>
              </div>
            </div>
          </div>
        </div>
        <div class="xd-row">
          <span class="xd-arrow is-long"><span class="xd-arrow-label">HTTP 或 stdio</span></span>
          <div class="xd-group">
            <span class="xd-group-label">应用的 MCP 端点：Protocols.Mcp</span>
            <div class="xd-row">
              <div class="xd-box is-left">
                <span class="xd-title">POST /mcp（MapXiHanMcp）或应用的 mcp 命令</span>
                <span class="xd-sub">tool = 暴露给 MCP 的操作，名字 {resource}_{verb}</span>
                <span class="xd-sub">每次 tools/call 经完整内核管道：认证、授权、校验、事务</span>
              </div>
              <div class="xd-col">
                <span class="xd-tag">可读可写</span>
                <span class="xd-tag">需要凭据</span>
              </div>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
