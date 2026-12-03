<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  {
    title: "选组合包",
    sub: "起点",
    items: ["Profiles.Minimal", "Profiles.Standard", "Profiles.Full"],
  },
  {
    title: "选宿主与协议",
    sub: "对外怎样暴露",
    items: ["Hosting.AspNetCore / CommandLine", "Protocols.Http · Grpc · Mcp", "Protocols.CloudEvents · Webhooks"],
  },
  {
    title: "按部署换 Provider",
    sub: "默认实现自动让位",
    items: ["Persistence.EntityFrameworkCore / SqlSugar", "Caching.Redis · Messaging.RabbitMQ …", "Security.Jwt · ObjectStorage.S3 …"],
  },
  {
    title: "加开发期工具",
    sub: "不进运行时依赖",
    items: ["Kernel.Generators · Persistence.Generators", "Kernel.Analyzers", "Testing · <领域>.Conformance"],
  },
];
</script>

<template>
  <XdFigure caption="选包的顺序：先用组合包得到一套能跑的默认实现，再按暴露方式加协议，按生产设施换 Provider，最后加编译期与测试用的工具链" :min-width="880">
    <div class="xd-row is-top">
      <template v-for="(step, index) in steps" :key="step.title">
        <div class="xd-col step">
          <div class="xd-box" :class="{ 'is-brand': index === 0 }">
            <span class="xd-title">{{ step.title }}</span>
            <span class="xd-sub">{{ step.sub }}</span>
          </div>
          <span v-for="item in step.items" :key="item" class="xd-tag">{{ item }}</span>
        </div>
        <span v-if="index < steps.length - 1" class="xd-arrow arrow" />
      </template>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  flex: 1;
}

.arrow {
  margin-top: 20px;
}
</style>
