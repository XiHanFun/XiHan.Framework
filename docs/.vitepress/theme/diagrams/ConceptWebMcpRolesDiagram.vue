<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const servers = [
  { transport: "stdio", title: "本机服务端", sub: "主机以子进程启动，经标准输入输出通信" },
  { transport: "Streamable HTTP", title: "远程服务端", sub: "已在运行的服务，经 HTTP POST 通信" },
];

const primitives = [
  { name: "工具 tools", who: "大模型决定调用", sample: "下单、查询订单" },
  { name: "资源 resources", who: "应用或用户选择附上", sample: "文件、数据库记录" },
  { name: "提示词 prompts", who: "用户挑选使用", sample: "预置的任务模板" },
];
</script>

<template>
  <XdFigure caption="MCP 的三个角色：主机里每个客户端连一个服务端，经 stdio 或 Streamable HTTP 交换 JSON-RPC 消息；服务端对外提供工具、资源与提示词三类能力" :min-width="800">
    <div class="xd-row">
      <div class="xd-group is-brand">
        <span class="xd-group-label">主机：AI 应用（桌面助手、IDE、智能体）</span>
        <div class="xd-col">
          <div class="xd-box is-brand">
            <span class="xd-title">大模型</span>
            <span class="xd-sub">决定下一步调哪个工具</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">客户端 A</span>
            <span class="xd-sub">与服务端一对一连接</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">客户端 B</span>
            <span class="xd-sub">与服务端一对一连接</span>
          </div>
        </div>
      </div>
      <div class="xd-col">
        <div v-for="server in servers" :key="server.title" class="xd-row">
          <div class="xd-arrow-label">
            <span>{{ server.transport }}</span>
            <span class="xd-arrow is-long" />
            <span>JSON-RPC 2.0</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">{{ server.title }}</span>
            <span class="xd-sub">{{ server.sub }}</span>
          </div>
        </div>
      </div>
      <div class="xd-group">
        <span class="xd-group-label">服务端提供的能力</span>
        <div class="xd-col">
          <div v-for="item in primitives" :key="item.name" class="xd-box is-left">
            <span class="xd-title">{{ item.name }}</span>
            <span class="xd-sub">{{ item.who }} · {{ item.sample }}</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
