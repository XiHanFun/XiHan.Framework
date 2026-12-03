<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { question: "只是写测试、做原型或演示？", answer: "Persistence.InMemory", note: "Standard 组合已含，什么都不用装" },
  { question: "已有 SqlSugar 代码？要按时间分表、读写分离、差异日志或运行时数据源？", answer: "Persistence.SqlSugar", note: "实体不必标 [SugarColumn]，映射由协议约定推出" },
  { question: "其余的新项目", answer: "Persistence.EntityFrameworkCore", note: "持有自己的 DbContext，用 EF Core 迁移管理表结构" },
];
</script>

<template>
  <XdFigure caption="自上而下逐条判断，第一条符合的就是建议的 Provider；换 Provider 不改操作代码，只改装配与连接配置" :min-width="760">
    <div class="xd-col">
      <div v-for="(step, index) in steps" :key="step.answer" class="xd-row">
        <div class="xd-box is-left question" :class="{ 'is-muted': index === steps.length - 1 }">
          <span class="xd-sub">{{ step.question }}</span>
        </div>
        <div class="xd-arrow-label">
          <span>{{ index === steps.length - 1 ? "否则" : "是" }}</span>
          <span class="xd-arrow is-brand" />
        </div>
        <div class="xd-box is-brand xd-fill">
          <span class="xd-title">{{ step.answer }}</span>
          <span class="xd-sub">{{ step.note }}</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.question {
  width: 330px;
}
</style>
