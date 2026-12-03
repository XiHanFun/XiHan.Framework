<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const manifest = [
  { title: "身份", sub: "Id · Version · Kind · Role" },
  { title: "能力", sub: "Provides · Requires" },
  { title: "资源", sub: "Bindings" },
  { title: "部署", sub: "NodeRoles" },
];

const registrations = [
  { title: "Services", sub: "服务注册" },
  { title: "AddMiddleware", sub: "管道阶段" },
  { title: "AddPermission", sub: "权限表" },
  { title: "AddGeneratedOperations", sub: "操作登记表" },
  { title: "AddStartupCheck", sub: "启动前核对" },
  { title: "GetBinding", sub: "读资源绑定" },
];
</script>

<template>
  <XdFigure caption="特性的两半：清单给内核读，用来求解图谱；Configure 在拓扑顺序上被调用一次，经 FeatureContext 显式登记" :min-width="760">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">Manifest：声明</span>
        <div class="xd-col">
          <div v-for="item in manifest" :key="item.title" class="xd-box is-left">
            <span class="xd-title">{{ item.title }}</span>
            <span class="xd-sub">{{ item.sub }}</span>
          </div>
          <div class="xd-box is-left is-muted">
            <span class="xd-title">Contributes</span>
            <span class="xd-sub">只是声明，内核不据此注册</span>
          </div>
        </div>
      </div>

      <div class="xd-row middle">
        <span class="xd-arrow" />
        <div class="xd-box is-brand">
          <span class="xd-title">AppBuilder.Build()</span>
          <span class="xd-sub">校验清单 · 求解图谱</span>
          <span class="xd-sub">拓扑顺序 · 核对绑定</span>
        </div>
        <span class="xd-arrow" />
      </div>

      <div class="xd-group">
        <span class="xd-group-label">Configure(FeatureContext)：登记</span>
        <div class="xd-grid" style="--xd-cols: 2">
          <div v-for="item in registrations" :key="item.title" class="xd-box">
            <span class="xd-title mono">{{ item.title }}</span>
            <span class="xd-sub">{{ item.sub }}</span>
          </div>
        </div>
        <div class="xd-box is-muted hosted">
          <span class="xd-title">IHostedFeature</span>
          <span class="xd-sub">运行期另有 StartAsync · StopAsync</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.middle {
  align-self: center;
}

.mono {
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
}

.hosted {
  margin-top: 10px;
}
</style>
