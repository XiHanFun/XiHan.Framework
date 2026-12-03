<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="AI 编程工具写代码前从文档与按版本钉住的知识库查证，写完后用应用自己的命令核对装配结果" :min-width="760">
    <div class="xd-col is-center">
      <div class="xd-row is-top">
        <div class="xd-group">
          <span class="xd-group-label">写代码前：查证</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">LLMs.txt 与单页 Markdown</span>
              <span class="xd-sub">文档站正文，讲概念、写法与取舍</span>
            </div>
            <div class="xd-box is-brand is-left">
              <span class="xd-title">xihan mcp 知识库</span>
              <span class="xd-sub">包、特性清单、配置键与缺省值、文档全文；</span>
              <span class="xd-sub">数据与项目引用的框架版本一致</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">PublicAPI.Shipped.txt</span>
              <span class="xd-sub">每个包公开的类型与成员</span>
            </div>
          </div>
        </div>
        <div class="xd-col is-center">
          <span class="xd-arrow is-long" />
          <div class="xd-box is-brand">
            <span class="xd-title">AI 编程工具</span>
            <span class="xd-sub">Claude Code · Cursor · VS Code · Codex</span>
          </div>
          <span class="xd-arrow is-long" />
        </div>
        <div class="xd-group">
          <span class="xd-group-label">写代码后：核对</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">graph</span>
              <span class="xd-sub">能力图谱：装配了哪些特性、谁提供哪个能力</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">pipeline</span>
              <span class="xd-sub">管道各阶段的中间件与最终顺序</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">operations · invoke</span>
              <span class="xd-sub">操作登记表与一次真实调用</span>
            </div>
          </div>
        </div>
      </div>
      <span class="xd-note">右侧命令由应用的命令行宿主提供，xihan 工具负责转发；应用还可以把自己的操作作为 MCP tool 交给 AI 工具调用</span>
    </div>
  </XdFigure>
</template>
