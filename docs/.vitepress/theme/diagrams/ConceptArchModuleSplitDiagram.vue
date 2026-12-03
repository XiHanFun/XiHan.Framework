<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const layers = ["接口层", "服务层", "数据层"];
const modules = [
  { name: "订单", contract: "订单的契约", impl: "订单的实现" },
  { name: "账单", contract: "账单的契约", impl: "账单的实现" },
  { name: "通知", contract: "通知的契约", impl: "通知的实现" },
];
</script>

<template>
  <XdFigure caption="按技术分层时改一个业务要横穿每一层；按能力拆分时一个业务落在一个模块里，模块之间只经契约往来，依赖指向更稳定的一侧" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-group side">
        <span class="xd-group-label">按技术分层</span>
        <div class="xd-col">
          <div v-for="layer in layers" :key="layer" class="xd-layer">
            <span class="xd-layer-name">{{ layer }}</span>
            <span class="xd-layer-body">订单 · 账单 · 通知 混在一起</span>
          </div>
          <span class="xd-note">加一个「账单催缴」要同时改三层，三层又被所有业务共用</span>
        </div>
      </div>

      <div class="xd-group is-brand side">
        <span class="xd-group-label">按能力拆分</span>
        <div class="xd-col">
          <div class="xd-row is-top">
            <div v-for="module in modules" :key="module.name" class="xd-col xd-fill">
              <div class="xd-box is-brand">
                <span class="xd-title">{{ module.name }}</span>
              </div>
              <div class="xd-box">
                <span class="xd-sub">{{ module.contract }}</span>
              </div>
              <div class="xd-box is-muted">
                <span class="xd-sub">{{ module.impl }}：模块内部</span>
              </div>
            </div>
          </div>
          <div class="xd-row">
            <span class="xd-note">账单要订单的数据</span>
            <span class="xd-arrow is-brand" />
            <span class="xd-note">只依赖「订单的契约」，看不到订单的实现</span>
          </div>
          <div class="xd-layer">
            <span class="xd-layer-name">共享抽象</span>
            <span class="xd-layer-body">持久化、缓存、消息等：按能力依赖，不按具体实现依赖</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.side {
  flex: 1 1 0;
  min-width: 380px;
}
</style>
