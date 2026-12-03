<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  {
    kind: "一元",
    shape: "一个请求 → 一个响应",
    use: "普通的查询与命令",
    level: "xd-good",
    support: "操作全部发布为一元方法",
  },
  {
    kind: "服务端流",
    shape: "一个请求 → 一串响应",
    use: "订阅状态变化、分批返回大结果",
    level: "xd-mid",
    support: "操作不发布；进程外插件协议的健康订阅 WatchHealth 用它",
  },
  {
    kind: "客户端流",
    shape: "一串请求 → 一个响应",
    use: "分块上传、批量写入",
    level: "xd-bad",
    support: "不提供",
  },
  {
    kind: "双向流",
    shape: "一串请求 ⇄ 一串响应",
    use: "聊天、实时协作",
    level: "xd-bad",
    support: "不提供",
  },
];
</script>

<template>
  <XdFigure caption="gRPC 的四种调用类型；最后一列是框架实际用到的部分，操作契约是一个请求对一个响应的模型，只发布为一元方法" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>调用类型</th>
          <th>消息流向</th>
          <th>典型用途</th>
          <th>本框架</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.kind">
          <td>{{ row.kind }}</td>
          <td>{{ row.shape }}</td>
          <td>{{ row.use }}</td>
          <td :class="row.level">{{ row.support }}</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
