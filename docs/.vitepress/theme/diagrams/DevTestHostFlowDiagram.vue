<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const start = [
  { title: "services 回调", sub: "先于全部特性登记" },
  { title: "configure(AppBuilder)", sub: "UseFeature / UseStandardProfile" },
  { title: "Build", sub: "求解能力图谱，执行各特性 Configure" },
  { title: "BuildServiceProvider", sub: "ValidateScopes = true" },
  { title: "App.StartAsync", sub: "失败：先释放容器再抛出" },
];
</script>

<template>
  <XdFigure caption="TestHost 的一生：启动时 services 回调先于特性登记，每次调用开一个新作用域走完整管道，释放时逆序停止特性再释放容器" :min-width="860">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">StartAsync</span>
        <div class="xd-row">
          <template v-for="(step, index) in start" :key="step.title">
            <div class="xd-box step" :class="{ 'is-brand': index === 0 }">
              <span class="xd-title">{{ step.title }}</span>
              <span class="xd-sub">{{ step.sub }}</span>
            </div>
            <span v-if="index < start.length - 1" class="xd-arrow" />
          </template>
        </div>
      </div>
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">每次调用</span>
          <div class="xd-row">
            <div class="xd-col is-center">
              <span class="xd-tag">InvokeAsync</span>
              <span class="xd-tag">InvokeOperationAsync</span>
              <span class="xd-tag">InvokeOperationRawAsync</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">CreateAsyncScope</span>
              <span class="xd-sub">一次调用一个作用域</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box is-brand">
              <span class="xd-title">完整管道</span>
              <span class="xd-sub">Ingress … Handle … Egress</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">Result / OperationResponse</span>
            </div>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">DisposeAsync（幂等）</span>
          <div class="xd-col is-center">
            <div class="xd-box">
              <span class="xd-title">App.StopAsync</span>
              <span class="xd-sub">依赖者先停</span>
            </div>
            <span class="xd-arrow is-down" />
            <div class="xd-box">
              <span class="xd-title">释放容器</span>
            </div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  min-width: 120px;
}
</style>
