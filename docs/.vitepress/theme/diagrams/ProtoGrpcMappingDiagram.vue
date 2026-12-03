<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const perCall = ["protobuf 字节", "ProtoDecoder", "JSON 载荷", "IOperationInvoker", "JSON 响应", "ProtoEncoder", "protobuf 字节"];
</script>

<template>
  <XdFigure caption="操作表在第一次解析时由登记表建成一次，方法绑定与 .proto 出自同一份描述；每次调用只在两种线格式之间按描述转换" :min-width="900">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">启动时建一次（GrpcOperationTable）</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">OperationRegistry</span>
            <span class="xd-sub">Expose 含 Grpc、非 Internal</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-col">
            <div class="xd-box is-left">
              <span class="xd-title">名字</span>
              <span class="xd-sub"><code>Methods:&lt;操作 ID&gt;</code> 或 <code>GrpcMethodConvention</code></span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">消息</span>
              <span class="xd-sub"><code>ProtoSchema.FromJsonSchema</code>（请求、响应各一个）</span>
            </div>
          </div>
          <span class="xd-arrow" />
          <div class="xd-col">
            <div class="xd-box is-brand is-left">
              <span class="xd-title">OperationMethodProvider</span>
              <span class="xd-sub">一元方法，<code>byte[]</code> 编组器</span>
            </div>
            <div class="xd-box is-left">
              <span class="xd-title">ProtoFileBuilder</span>
              <span class="xd-sub"><code>MapXiHanProto()</code> → <code>/operations.proto</code></span>
            </div>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group">
        <span class="xd-group-label">每次调用</span>
        <div class="xd-row">
          <template v-for="(step, index) in perCall" :key="index">
            <div class="xd-box step" :class="{ 'is-brand': step === 'IOperationInvoker' }">{{ step }}</div>
            <span v-if="index < perCall.length - 1" class="xd-arrow" />
          </template>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  padding: 6px 8px;
  font-family: var(--vp-font-family-mono);
  font-size: 12px;
}
</style>
