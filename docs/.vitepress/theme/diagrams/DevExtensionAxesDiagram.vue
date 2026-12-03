<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三条扩展轴接进内核的位置不同：能力包进能力图谱，插件经协议握手接进管道与登记表，协议适配器把登记表发布到线协议上" :min-width="880">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">能力包（主轴）</span>
        <div class="xd-col">
          <div class="xd-box is-left is-brand">
            <span class="xd-title">IFeature + Manifest</span>
            <span class="xd-sub">Provider：Kind / Role = Provider</span>
            <span class="xd-sub">业务能力包：Kind = Capability</span>
          </div>
          <span class="xd-tag">UseFeature&lt;T&gt;()</span>
          <span class="xd-tag">Configure：服务 · 权限 · 中间件 · 操作 · 消息处理</span>
        </div>
      </div>
      <div class="xd-col is-center core">
        <span class="xd-arrow" />
      </div>
      <div class="xd-col is-center">
        <div class="xd-box is-brand">
          <span class="xd-title">能力图谱</span>
          <span class="xd-sub">按能力 ID 求解、选 Provider</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">执行管道 · OperationRegistry</span>
          <span class="xd-sub">固定阶段 · 操作描述与 Schema</span>
        </div>
        <span class="xd-arrow is-up" />
        <div class="xd-group">
          <span class="xd-group-label">插件</span>
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">kind: plugin 的独立制品</span>
              <span class="xd-sub">InProcess · OutOfProcess · Wasm</span>
            </div>
            <span class="xd-tag">握手声明的操作、订阅、（Wasm）中间件</span>
          </div>
        </div>
      </div>
      <div class="xd-col is-center core">
        <span class="xd-arrow" />
      </div>
      <div class="xd-group">
        <span class="xd-group-label">协议适配器</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">Protocols.*</span>
            <span class="xd-sub">读 OperationDescriptor，按 Expose 过滤</span>
          </div>
          <span class="xd-tag">解码为 OperationRequest</span>
          <span class="xd-tag">IOperationInvoker.InvokeAsync</span>
          <span class="xd-tag">编码 OperationResponse</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.core {
  align-self: center;
}
</style>
