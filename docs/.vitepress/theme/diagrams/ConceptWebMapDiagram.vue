<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  {
    name: "框架架构",
    note: "应用怎样组装与执行",
    items: ["依赖注入与控制反转", "模块化", "微内核", "管道与中间件", "面向切面编程", "渐进式框架", "语言中立规范与多语言 SDK"],
  },
  {
    name: "业务与数据",
    note: "业务代码与数据怎样组织",
    items: ["领域驱动设计", "CQRS", "事件驱动", "多租户"],
  },
  {
    name: "分布式与运维",
    note: "多实例怎样协作与观测",
    items: ["缓存", "消息队列", "分布式锁", "可观测性"],
  },
];

const protocols = ["HTTP", "REST 与 OpenAPI", "gRPC", "MCP", "CloudEvents 与 Webhook", "动态 API"];
</script>

<template>
  <XdFigure caption="本章的概念按所处位置分成五组：调用经协议进入，框架架构决定应用怎样组装与执行，业务与数据、分布式与运维和它并列，全部运行在 .NET 之上；前端与业务应用的概念在另两站" :min-width="760">
    <div class="xd-col">
      <div class="xd-group is-brand">
        <span class="xd-group-label">协议与接口：外部世界怎样调用应用</span>
        <div class="tags">
          <span v-for="item in protocols" :key="item" class="xd-tag is-brand">{{ item }}</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div v-for="group in groups" :key="group.name" class="xd-group xd-fill">
          <span class="xd-group-label">{{ group.name }}：{{ group.note }}</span>
          <div class="tags">
            <span v-for="item in group.items" :key="item" class="xd-tag">{{ item }}</span>
          </div>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">运行平台</span>
        <span class="xd-layer-body">.NET 与 ASP.NET Core：运行时、通用主机、Kestrel、中间件、源生成器、Native AOT</span>
      </div>
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">视图组件站的概念章</span>
          <span class="xd-sub">前端基础 · Vue · React · Web Components · Headless · 设计令牌 · 无障碍</span>
        </div>
        <div class="xd-box is-muted">
          <span class="xd-title">基础应用站的概念章</span>
          <span class="xd-sub">前后端分离 · 中后台 · 多租户 SaaS 业务 · RBAC/ABAC · JWT/OAuth/OIDC · 实时通信 · 部署运维</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.tags {
  display: flex;
  flex-wrap: wrap;
  gap: 2px;
}
</style>
