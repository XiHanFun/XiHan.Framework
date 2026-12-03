<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 100, title: "协议宿主", sub: "HTTP · gRPC · MCP · 命令行" },
  { x: 330, title: "AuthenticationMiddleware", sub: "Authenticate 阶段" },
  { x: 560, title: "ICredentialHandler", sub: "按方案名选中的一个" },
  { x: 770, title: "之后的阶段", sub: "Tenant · Authorize · Handle" },
];
</script>

<template>
  <XdFigure caption="凭据由宿主原样放进调用上下文，Authenticate 阶段按方案名交给处理器换成主体，之后的阶段只读安全上下文" :min-width="880">
    <svg class="xd-svg" width="870" height="470" viewBox="0 0 870 470" role="img" aria-label="Authenticate 阶段时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 92" y="8" width="184" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="460" />
      </g>

      <line class="xd-s-line" x1="100" y1="92" x2="326" y2="92" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="215" y="85" text-anchor="middle">Ingress：SetCredential</text>
      <text class="xd-s-mono" x="215" y="110" text-anchor="middle">Authorization: Bearer …</text>

      <rect class="xd-s-plain" x="238" y="128" width="184" height="46" rx="6" />
      <text class="xd-s-text" x="330" y="147" text-anchor="middle">按 Scheme 找处理器</text>
      <text class="xd-s-sub" x="330" y="165" text-anchor="middle">找不到 → SECURITY_VALIDATION_001</text>

      <line class="xd-s-line is-brand" x1="330" y1="206" x2="556" y2="206" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="445" y="199" text-anchor="middle">AuthenticateAsync(credential, context)</text>

      <line class="xd-s-line is-dash" x1="560" y1="250" x2="334" y2="250" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="445" y="243" text-anchor="middle">Result&lt;Principal&gt;</text>
      <text class="xd-s-sub" x="445" y="268" text-anchor="middle">无效 · 过期 · 签名不符 → SECURITY_DENIED_003</text>

      <line class="xd-s-line is-brand" x1="330" y1="306" x2="766" y2="306" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="548" y="299" text-anchor="middle">SetSecurity：新主体 + 已有的租户</text>
      <text class="xd-s-sub" x="548" y="324" text-anchor="middle">之后的阶段只读 context.GetSecurity()</text>

      <rect class="xd-s-plain" x="200" y="344" width="260" height="46" rx="6" />
      <text class="xd-s-text" x="330" y="363" text-anchor="middle">没有凭据：保持匿名，继续往下</text>
      <text class="xd-s-sub" x="330" y="381" text-anchor="middle">RequireAuthentication 为真 → SECURITY_DENIED_001</text>

      <line class="xd-s-line is-dash" x1="330" y1="424" x2="104" y2="424" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="215" y="417" text-anchor="middle">失败结果</text>
      <text class="xd-s-sub" x="215" y="442" text-anchor="middle">Egress：401 + WWW-Authenticate</text>
    </svg>
  </XdFigure>
</template>
