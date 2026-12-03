<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 110, title: "客户端", sub: "浏览器 · App" },
  { x: 380, title: "应用", sub: "IBlobMultipartStore · IBlobUrlSigner" },
  { x: 650, title: "对象存储", sub: "S3 桶 · 文件系统暂存区" },
];
</script>

<template>
  <XdFigure caption="分片直传：应用发起上传并给每一片签地址，内容由客户端直接写进存储；中断后按已上传分片续传，最后由应用完成合并" :min-width="780">
    <svg class="xd-svg" width="760" height="520" viewBox="0 0 760 520" role="img" aria-label="分片上传与断点续传时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 105" y="8" width="210" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="510" />
      </g>

      <line class="xd-s-line" x1="110" y1="86" x2="376" y2="86" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="245" y="80" text-anchor="middle">请求上传（文件名、分片数）</text>
      <line class="xd-s-line" x1="380" y1="86" x2="646" y2="86" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="515" y="80" text-anchor="middle">StartAsync</text>
      <line class="xd-s-line is-dash" x1="650" y1="110" x2="384" y2="110" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="515" y="126" text-anchor="middle">BlobMultipartUpload（含上传标识）</text>

      <line class="xd-s-line is-dash" x1="380" y1="152" x2="114" y2="152" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="245" y="146" text-anchor="middle">上传标识 + 每片的签名地址</text>
      <text class="xd-s-mono" x="245" y="168" text-anchor="middle">BlobUrlRequest.ForPart(upload, n)</text>

      <line class="xd-s-line is-brand" x1="110" y1="210" x2="646" y2="210" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="378" y="204" text-anchor="middle">PUT 第 1…n 片（除最后一片外每片至少 5 MiB）</text>
      <line class="xd-s-line is-dash" x1="650" y1="236" x2="114" y2="236" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="378" y="252" text-anchor="middle">每片响应头里的 ETag</text>

      <rect class="xd-s-group" x="20" y="274" width="720" height="118" rx="6" />
      <text class="xd-s-sub" x="32" y="292">中断后续传</text>
      <line class="xd-s-line" x1="110" y1="318" x2="376" y2="318" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="245" y="312" text-anchor="middle">查询已上传的分片</text>
      <line class="xd-s-line" x1="380" y1="318" x2="646" y2="318" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="515" y="312" text-anchor="middle">ListPartsAsync</text>
      <line class="xd-s-line is-dash" x1="380" y1="350" x2="114" y2="350" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="245" y="344" text-anchor="middle">已有编号与 ETag，只补缺的</text>
      <text class="xd-s-sub" x="515" y="372" text-anchor="middle">签名过期就重新签对应分片</text>

      <line class="xd-s-line" x1="110" y1="428" x2="376" y2="428" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="245" y="422" text-anchor="middle">完成（编号与 ETag 清单）</text>
      <line class="xd-s-line is-brand" x1="380" y1="428" x2="646" y2="428" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="515" y="422" text-anchor="middle">CompleteAsync</text>
      <line class="xd-s-line is-dash" x1="650" y1="460" x2="384" y2="460" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="515" y="476" text-anchor="middle">合并为一个对象，返回 BlobMetadata</text>
      <text class="xd-s-sub" x="245" y="496" text-anchor="middle">放弃上传：AbortAsync（幂等）</text>
    </svg>
  </XdFigure>
</template>
