<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

type Level = "xd-good" | "xd-mid" | "xd-bad";

const rows: { aspect: string; cells: [string, Level][] }[] = [
  {
    aspect: "每个接口的样板代码",
    cells: [["多：路由、绑定、授权逐个写", "xd-bad"], ["少", "xd-good"], ["少", "xd-good"]],
  },
  {
    aspect: "路由由什么决定",
    cells: [["自己写", "xd-mid"], ["类名与方法名的约定", "xd-mid"], ["操作 ID 与请求的形状", "xd-mid"]],
  },
  {
    aspect: "怎样发现接口",
    cells: [["显式映射", "xd-good"], ["启动时反射扫描程序集", "xd-bad"], ["编译期生成登记代码", "xd-good"]],
  },
  {
    aspect: "Native AOT",
    cells: [["可以", "xd-good"], ["难，依赖反射与运行期生成代码", "xd-bad"], ["可以", "xd-good"]],
  },
  {
    aspect: "契约写错何时暴露",
    cells: [["运行期或测试", "xd-mid"], ["运行期", "xd-bad"], ["编译期诊断，启动时核对", "xd-good"]],
  },
  {
    aspect: "同一业务的多种协议",
    cells: [["每种协议各写一套入口", "xd-bad"], ["通常只有 HTTP", "xd-mid"], ["HTTP、gRPC、MCP、命令行共用", "xd-good"]],
  },
  {
    aspect: "响应形态",
    cells: [["任意：文件、流、HTML", "xd-good"], ["受约定限制", "xd-mid"], ["只有 JSON 进、JSON 出", "xd-mid"]],
  },
];
</script>

<template>
  <XdFigure caption="三种发布 HTTP 接口的方式：手写端点最灵活，运行时约定最省事但依赖反射，契约加源生成器在编译期完成推导" :min-width="820">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>手写端点</th>
          <th>运行时约定</th>
          <th>契约加源生成器（本框架）</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="row in rows" :key="row.aspect">
          <td>{{ row.aspect }}</td>
          <td v-for="(cell, index) in row.cells" :key="index" :class="cell[1]">{{ cell[0] }}</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
