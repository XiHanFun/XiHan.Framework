<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  { aspect: "是什么", app: "你的应用作为 MCP 服务端", cli: "框架自身的离线知识库" },
  { aspect: "谁来用", app: "调用业务的 AI 助手与智能体", cli: "写代码时的 AI 编程工具" },
  { aspect: "工具从哪来", app: "Expose 含 Mcp 的操作，名字 {resource}_{verb}", cli: "三个只读工具：xihan_framework_info、xihan_framework_config、xihan_framework_search" },
  { aspect: "传输", app: "Streamable HTTP（POST /mcp）或命令行宿主的 mcp 命令（stdio）", cli: "stdio" },
  { aspect: "身份与权限", app: "每次 tools/call 经完整管道认证、授权", cli: "无，只读公开资料" },
  { aspect: "怎么启动", app: "MapXiHanMcp()，或 dotnet run -- mcp", cli: "dnx XiHan.Framework.Cli，或 setup 写进工具配置" },
];
</script>

<template>
  <XdFigure caption="框架里的两处 MCP：Protocols.Mcp 把应用的操作发布成工具，xihan mcp 给 AI 编程工具查框架资料；后者本身也是用 Protocols.Mcp 搭起来的" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th />
          <th><code>Protocols.Mcp</code></th>
          <th><code>xihan mcp</code></th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.aspect">
          <td>{{ row.aspect }}</td>
          <td class="cell">{{ row.app }}</td>
          <td class="cell">{{ row.cli }}</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>

<style scoped>
.xd-table td.cell {
  text-align: left;
}
</style>
