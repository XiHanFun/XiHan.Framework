<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 110, title: "gRPC 客户端", sub: "由 .proto 生成的桩代码" },
  { x: 380, title: "OperationMethodProvider", sub: "Protocols.Grpc · HTTP/2" },
  { x: 650, title: "内核管道", sub: "IOperationInvoker → 操作" },
];
</script>

<template>
  <XdFigure caption="一次 gRPC 一元调用：请求头建上下文、protobuf 按 Schema 解成 JSON 进管道，响应再编码回 protobuf，错误码与 trace-id 走尾部元数据" :min-width="780">
    <svg class="xd-svg" width="760" height="520" viewBox="0 0 760 520" role="img" aria-label="gRPC 调用时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 110" y="8" width="220" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="510" />
      </g>

      <line class="xd-s-line is-dash" x1="110" y1="86" x2="376" y2="86" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="245" y="80" text-anchor="middle">GET /operations.proto（一次）</text>
      <text class="xd-s-sub" x="245" y="102" text-anchor="middle">HTTP/1.1 端口，生成客户端用</text>

      <line class="xd-s-line is-brand" x1="110" y1="140" x2="376" y2="140" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="245" y="134" text-anchor="middle">/Orders/Create（h2）</text>
      <text class="xd-s-sub" x="245" y="156" text-anchor="middle">authorization · grpc-timeout · traceparent</text>

      <rect class="xd-s-plain" x="400" y="174" width="340" height="96" rx="6" />
      <text class="xd-s-text" x="412" y="194">请求头 → 调用上下文，来源 grpc /Orders/Create</text>
      <text class="xd-s-text" x="412" y="214">端点上的授权约定叠加进这次调用</text>
      <text class="xd-s-text" x="412" y="234">未在服务状态 → Unavailable，不进管道</text>
      <text class="xd-s-text" x="412" y="254">protobuf → JSON；解不出 → InvalidArgument</text>

      <line class="xd-s-line is-brand" x1="380" y1="300" x2="646" y2="300" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="515" y="294" text-anchor="middle">InvokeAsync(context, JSON)</text>
      <text class="xd-s-sub" x="515" y="316" text-anchor="middle">认证 · 授权 · 校验 · 事务 · Handle</text>

      <line class="xd-s-line is-dash" x1="650" y1="350" x2="384" y2="350" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="344" text-anchor="middle">Result：响应 JSON 或 Error</text>

      <rect class="xd-s-plain" x="400" y="368" width="340" height="56" rx="6" />
      <text class="xd-s-text" x="412" y="388">JSON → protobuf；编不出 → Internal</text>
      <text class="xd-s-text" x="412" y="408">Error 按 KIND 映射成 gRPC 状态</text>

      <line class="xd-s-line" x1="380" y1="456" x2="114" y2="456" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="245" y="450" text-anchor="middle">响应消息 + 尾部元数据</text>
      <text class="xd-s-mono" x="245" y="474" text-anchor="middle">xihan-trace-id（总有）</text>
      <text class="xd-s-mono" x="245" y="492" text-anchor="middle">xihan-error-code · grpc-message（失败时）</text>
    </svg>
  </XdFigure>
</template>
