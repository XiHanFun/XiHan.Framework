<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const rows = [
  { pain: "依赖关系到运行时才知道", fix: "清单按能力 ID 声明依赖，构建期求解能力图谱，缺失与冲突启动前报错" },
  { pain: "横切逻辑没有固定位置", fix: "固定十一个阶段的管道，中间件按阶段、约束与归属排序，可打印" },
  { pain: "一个业务三份胶水", fix: "[Operation] 声明一次，生成 Schema，HTTP、gRPC、MCP、命令行共用" },
  { pain: "开发环境离不开基础设施", fix: "每个抽象配零外部依赖的默认实现，上线时 UseFeature 一个 Provider" },
  { pain: "架构约束靠人记", fix: "依赖方向、命名、零反射、本地化由架构测试与分析器执行" },
];
</script>

<template>
  <XdFigure caption="五个常见痛点与框架给出的解法：每个解法都落在一个可以被机器检查的位置上" :min-width="760">
    <div class="xd-col">
      <div v-for="row in rows" :key="row.pain" class="xd-row">
        <div class="xd-box is-muted pain"><span class="xd-title">{{ row.pain }}</span></div>
        <span class="xd-arrow is-brand" />
        <div class="xd-box is-left xd-fill"><span class="xd-sub">{{ row.fix }}</span></div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.pain {
  width: 200px;
}
</style>
