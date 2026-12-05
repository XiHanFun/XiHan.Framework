<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const eras = [
  { when: "2021 年起", title: "前史", sub: "公共类库、三层架构、改造 ABP" },
  { when: "2024 年 8 月起", title: "0.x", sub: "建仓，模块化框架成形" },
  { when: "2025 年 8 月起", title: "1.x", sub: "实体、仓储与动态 WebAPI" },
  { when: "2026 年上半年", title: "2.x 与 3.x", sub: "横切能力补齐" },
  { when: "2026 年 8 月到 10 月", title: "4.x", sub: "收口与反思" },
];

const phases = ["P0 定边界", "P1 内核", "P2 子系统", "P3 协议与宿主", "P4 插件与跨语言", "P5 走向正式版"];
</script>

<template>
  <XdFigure caption="两段历史：0.x 到 4.x 是在 ABP 骨架上「缺什么加什么」的全家桶路线；2026 年 10 月起第五代从零重写，按六个阶段的退出条件推进，12 月 1 日发布首个正式版" :min-width="980">
    <div class="xd-col">
      <div class="xd-row">
        <template v-for="(era, index) in eras" :key="era.title">
          <span v-if="index > 0" class="xd-arrow" />
          <div class="xd-box is-muted xd-fill">
            <span class="xd-sub">{{ era.when }}</span>
            <span class="xd-title">{{ era.title }}</span>
            <span class="xd-sub">{{ era.sub }}</span>
          </div>
        </template>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">2026 年 10 月起：第五代从零重写，按门槛推进</span>
        <div class="xd-row">
          <template v-for="(phase, index) in phases" :key="phase">
            <span v-if="index > 0" class="xd-arrow is-brand" />
            <span class="xd-tag is-brand">{{ phase }}</span>
          </template>
        </div>
        <div class="xd-row">
          <span class="xd-tag">11 月 5 日 预览版</span>
          <span class="xd-arrow" />
          <span class="xd-tag">11 月 13 日 候选版</span>
          <span class="xd-arrow" />
          <span class="xd-tag is-brand">12 月 1 日 正式版</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
