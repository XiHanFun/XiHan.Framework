<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="xihan 借用命令行宿主的解析与失败输出，自有命令在工具进程里完成，转发命令交给应用自己的命令行宿主" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-col is-center">
        <div class="xd-box is-brand">
          <span class="xd-title">xihan &lt;命令&gt; …</span>
          <span class="xd-sub">.NET 工具 XiHan.Framework.Cli</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left">
          <span class="xd-title">CliHost</span>
          <span class="xd-sub">CommandLineParser 解析参数</span>
          <span class="xd-sub">CommandLineRunner 选命令、写帮助</span>
          <span class="xd-sub">失败：stderr 一行 JSON + 退出码</span>
          <span class="xd-sub">文案按 --locale 协商</span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-col">
        <div class="xd-group">
          <span class="xd-group-label">自有命令：在工具进程里完成</span>
          <div class="xd-grid" style="--xd-cols: 2">
            <div class="xd-box is-left">
              <span class="xd-title">pack</span>
              <span class="xd-sub">xihan.app.json → deploy/</span>
              <span class="xd-sub">Dockerfile · Kustomize · Compose · Aspire</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">plugin verify</span>
              <span class="xd-sub">以宿主身份启动插件进程</span>
              <span class="xd-sub">逐个用例核对插件协议</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">mcp</span>
              <span class="xd-sub">内嵌最小 XiHan 应用：</span>
              <span class="xd-sub">Protocols.Mcp + 知识库特性</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">setup</span>
              <span class="xd-sub">把 mcp 服务与使用技能</span>
              <span class="xd-sub">写进编码助手的项目配置</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">migrate</span>
              <span class="xd-sub">Roslyn 语法级改写</span>
              <span class="xd-sub">当前没有登记规则集</span>
            </div>
            <div class="xd-box is-muted">
              <span class="xd-title">version · help</span>
              <span class="xd-sub">框架版本、命令列表</span>
            </div>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">转发命令：交给应用</span>
          <div class="xd-row">
            <div class="xd-box is-left">
              <span class="xd-title">graph · pipeline · operations · invoke</span>
              <span class="xd-sub">以及 &lt;资源&gt; &lt;动词&gt; 简写</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-left">
              <span class="xd-title">dotnet run --project … -- &lt;命令&gt;</span>
              <span class="xd-sub">应用的 Hosting.CommandLine 执行</span>
              <span class="xd-sub">退出码原样返回</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
