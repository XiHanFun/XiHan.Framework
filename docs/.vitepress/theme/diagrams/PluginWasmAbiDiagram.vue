<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;
</script>

<template>
  <XdFigure caption="一次导出调用怎样借线性内存交换 JSON：宿主向模块要一块内存写请求，模块把响应的位置与长度拼成一个 i64 交回，宿主复制后再让模块释放" :min-width="740">
    <svg class="xd-svg" width="720" height="430" viewBox="0 0 720 430" role="img" aria-label="Wasm ABI 的内存交换">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" x="60" y="8" width="180" height="44" rx="6" />
      <text class="xd-s-title" x="150" y="27" text-anchor="middle">宿主</text>
      <text class="xd-s-sub" x="150" y="44" text-anchor="middle">WasmPluginHost · wasmtime</text>
      <line class="xd-s-line is-dash" x1="150" y1="52" x2="150" y2="420" />

      <rect class="xd-s-brand" x="440" y="8" width="180" height="44" rx="6" />
      <text class="xd-s-title" x="530" y="27" text-anchor="middle">插件模块</text>
      <text class="xd-s-sub" x="530" y="44" text-anchor="middle">导出 memory 的 reactor</text>
      <line class="xd-s-line is-dash" x1="530" y1="52" x2="530" y2="420" />

      <line class="xd-s-line" x1="150" y1="88" x2="526" y2="88" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="340" y="82" text-anchor="middle">xihan_alloc(len)</text>
      <line class="xd-s-line is-dash" x1="530" y1="112" x2="154" y2="112" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="340" y="128" text-anchor="middle">返回偏移 ptr；返回 0 即分配失败</text>

      <line class="xd-s-line" x1="150" y1="160" x2="526" y2="160" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="340" y="154" text-anchor="middle">把请求的 proto3 JSON 写进 [ptr, ptr + len)</text>

      <line class="xd-s-line is-brand" x1="150" y1="200" x2="526" y2="200" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="340" y="194" text-anchor="middle">xihan_invoke(ptr, len)</text>
      <text class="xd-s-sub" x="340" y="216" text-anchor="middle">请求内存由插件处理完后自己回收</text>

      <rect class="xd-s-group" x="190" y="232" width="300" height="62" rx="6" />
      <line class="xd-s-line is-dash" x1="530" y1="262" x2="154" y2="262" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="340" y="256" text-anchor="middle">xihan.log / xihan.invoke / xihan.publish</text>
      <text class="xd-s-sub" x="340" y="282" text-anchor="middle">可选的回调：查权限，嵌套不超过 8 层</text>

      <line class="xd-s-line is-brand" x1="530" y1="326" x2="154" y2="326" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="340" y="320" text-anchor="middle">i64 = (ptr &lt;&lt; 32) | len</text>
      <text class="xd-s-sub" x="340" y="342" text-anchor="middle">返回 0：没有响应，按崩溃处理</text>

      <line class="xd-s-line" x1="150" y1="382" x2="526" y2="382" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="340" y="376" text-anchor="middle">xihan_free(ptr, len)</text>
      <text class="xd-s-sub" x="340" y="400" text-anchor="middle">宿主先复制出响应再释放</text>
    </svg>
  </XdFigure>
</template>
