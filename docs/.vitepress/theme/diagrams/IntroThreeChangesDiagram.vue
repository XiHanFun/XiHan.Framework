<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三易模型：越往下越小、越稳。原语层只增不改，内核在大版本内不破坏，其上的子系统、Provider、宿主与协议各自演进，以一致性测试判定兼容" :min-width="720">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">变易</span>
        <div class="xd-layer-body">
          <span class="xd-tag">子系统抽象</span>
          <span class="xd-tag">默认实现</span>
          <span class="xd-tag">Provider</span>
          <span class="xd-tag">宿主</span>
          <span class="xd-tag">协议</span>
          <span class="xd-tag">插件</span>
          <span class="xd-note">各自演进，通过一致性测试即兼容</span>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">简易</span>
        <div class="xd-layer-body">
          <span class="xd-tag is-brand">Kernel</span>
          <span class="xd-note">特性契约、能力图谱、执行管道、宿主、诊断、安全原语、操作契约；大版本内不破坏</span>
        </div>
      </div>
      <div class="xd-layer is-brand">
        <span class="xd-layer-name">不易</span>
        <div class="xd-layer-body">
          <span class="xd-tag is-brand">Primitives</span>
          <span class="xd-note">Result、Error、Maybe、调用上下文契约、清单模型、管道阶段；只增不改，跨大版本不破坏</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
