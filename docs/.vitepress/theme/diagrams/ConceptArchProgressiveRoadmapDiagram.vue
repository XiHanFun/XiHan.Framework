<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const stages = [
  { name: "原型", lines: ["Profiles.Minimal", "加一个协议适配器", "零外部设施"] },
  { name: "业务服务", lines: ["Profiles.Standard", "持久化、缓存、多租户、安全、消息", "全部是内存默认实现"] },
  { name: "上线", lines: ["按设施加 Provider", "SqlSugar 或 EF Core、Redis、RabbitMQ、Jwt", "默认实现自动让位"] },
  { name: "平台化", lines: ["Profiles.Full", "对象存储、调度、审计、工作流", "HTTP、gRPC、MCP、CloudEvents"] },
  { name: "规模化", lines: ["按节点角色拆 http 与 worker", "xihan pack 产出部署物", "插件与别的语言接进来"] },
];
</script>

<template>
  <XdFigure caption="从最小组合出发，每一步只加包、加 UseFeature 或改配置；业务能力包从第一天起就按能力声明依赖，整条路上不用改写" :min-width="940">
    <div class="xd-col">
      <div class="xd-row is-top">
        <template v-for="(stage, index) in stages" :key="stage.name">
          <div class="xd-box stage" :class="{ 'is-brand': index === 0 }">
            <span class="xd-title">{{ stage.name }}</span>
            <span v-for="line in stage.lines" :key="line" class="xd-sub">{{ line }}</span>
          </div>
          <span v-if="index < stages.length - 1" class="xd-arrow is-brand step" />
        </template>
      </div>
      <div class="xd-layer is-brand">
        <span class="xd-layer-name">贯穿始终</span>
        <span class="xd-layer-body">业务能力包：操作契约、清单里按能力 ID 写的依赖、Configure 里的显式登记</span>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">随时可退</span>
        <span class="xd-layer-body">组合包只是一串 UseFeature，任何时候都可以换成逐个引用单包</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.stage {
  width: 156px;
}

.step {
  align-self: center;
}
</style>
