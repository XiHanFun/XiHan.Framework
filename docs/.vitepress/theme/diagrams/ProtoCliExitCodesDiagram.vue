<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  { code: "0", constant: "Success", from: "成功", example: "stdout 一行响应 JSON" },
  { code: "1", constant: "Unexpected", from: "其他 KIND（含 UNEXPECTED）", example: "未处理的异常转成的错误" },
  { code: "2", constant: "Validation", from: "VALIDATION", example: "KERNEL_VALIDATION_003 请求不合契约" },
  { code: "3", constant: "NotFound", from: "NOTFOUND", example: "HOSTING_NOTFOUND_001 操作没暴露给命令行" },
  { code: "4", constant: "Denied", from: "DENIED", example: "SECURITY_DENIED_001 未认证、_004 缺权限" },
  { code: "5", constant: "Conflict", from: "CONFLICT", example: "并发冲突、唯一约束" },
  { code: "6", constant: "Unavailable", from: "UNAVAILABLE", example: "限流、熔断、存储不可达" },
  { code: "7", constant: "Timeout", from: "TIMEOUT", example: "--timeout 到期" },
  { code: "8", constant: "Cancelled", from: "CANCELLED · Ctrl+C", example: "命令被取消" },
  { code: "64", constant: "Usage", from: "用法错误（显式给出）", example: "HOSTING_VALIDATION_001、HOSTING_NOTFOUND_002、没有命令" },
];
</script>

<template>
  <XdFigure caption="退出码由 CommandLineExitCodes.For 按错误码的 KIND 段给出，用法错误固定为 64" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>退出码</th>
          <th><code>CommandLineExitCodes</code></th>
          <th>来自</th>
          <th>典型情形</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.code">
          <td><span :class="row.code === '0' ? 'xd-good' : row.code === '64' ? 'xd-mid' : 'xd-bad'">{{ row.code }}</span></td>
          <td><code>{{ row.constant }}</code></td>
          <td>{{ row.from }}</td>
          <td>{{ row.example }}</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
