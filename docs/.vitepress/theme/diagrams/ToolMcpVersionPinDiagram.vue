<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="版本钉住：setup 读出项目引用的框架版本写进启动命令，dnx 按这个版本运行工具，查到的数据与项目一致；mcp 每次启动再核对一次" :min-width="900">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-left">
          <span class="xd-title">项目文件</span>
          <span class="xd-sub">.csproj / .props 里的</span>
          <span class="xd-sub">XiHan.Framework.* 包版本</span>
        </div>
        <span class="xd-arrow"><span class="xd-arrow-label">读出</span></span>
        <div class="xd-box is-brand is-left">
          <span class="xd-title">xihan setup</span>
          <span class="xd-sub">引用最多的那个版本；</span>
          <span class="xd-sub">--pin 可另行指定</span>
        </div>
        <span class="xd-arrow"><span class="xd-arrow-label">写入</span></span>
        <div class="xd-box is-left">
          <span class="xd-title">编码助手的 MCP 配置</span>
          <span class="xd-sub">dnx XiHan.Framework.Cli@&lt;版本&gt;</span>
          <span class="xd-sub">--yes -- mcp</span>
        </div>
        <span class="xd-arrow"><span class="xd-arrow-label">启动</span></span>
        <div class="xd-box is-left">
          <span class="xd-title">该版本的工具</span>
          <span class="xd-sub">嵌入的清单、配置键、文档</span>
          <span class="xd-sub">都属于这一版</span>
        </div>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted is-left">
          <span class="xd-title">xihan mcp 启动时再检测一次</span>
          <span class="xd-sub">项目版本 ≠ 工具版本：stderr 写一行提示，同一句话追加到服务端说明，</span>
          <span class="xd-sub">建议改用 dnx XiHan.Framework.Cli@&lt;项目版本&gt; --yes -- mcp；服务照常提供</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
