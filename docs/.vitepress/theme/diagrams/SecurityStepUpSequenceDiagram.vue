<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 110, title: "客户端", sub: "浏览器 · App" },
  { x: 430, title: "应用服务", sub: "Authorize 阶段" },
  { x: 730, title: "登录服务 / 身份提供方", sub: "应用自己实现" },
];
</script>

<template>
  <XdFigure caption="二次验证：令牌里的 auth_time 太旧时返回 401 与 RFC 9470 质询，客户端让用户重新验证、换到新令牌后重试" :min-width="860">
    <svg class="xd-svg" width="850" height="470" viewBox="0 0 850 470" role="img" aria-label="二次验证时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 100" y="8" width="200" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="460" />
      </g>

      <line class="xd-s-line" x1="110" y1="92" x2="426" y2="92" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="270" y="85" text-anchor="middle">调用 payouts.approve</text>
      <text class="xd-s-sub" x="270" y="110" text-anchor="middle">令牌的 auth_time 是两小时前</text>

      <rect class="xd-s-plain" x="300" y="126" width="260" height="46" rx="6" />
      <text class="xd-s-text" x="430" y="145" text-anchor="middle">权限满足 → 判定 StepUpMaxAge = 300</text>
      <text class="xd-s-sub" x="430" y="163" text-anchor="middle">auth_time 距今超过 300 秒</text>

      <line class="xd-s-line is-dash" x1="430" y1="204" x2="114" y2="204" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="270" y="197" text-anchor="middle">401 · SECURITY_DENIED_007</text>
      <text class="xd-s-mono" x="270" y="222" text-anchor="middle">error="insufficient_user_authentication"</text>
      <text class="xd-s-mono" x="270" y="238" text-anchor="middle">max_age="300"</text>

      <line class="xd-s-line is-brand" x1="110" y1="276" x2="726" y2="276" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="580" y="269" text-anchor="middle">重新验证（TOTP、Passkey 等）</text>

      <line class="xd-s-line is-dash" x1="730" y1="318" x2="114" y2="318" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="580" y="311" text-anchor="middle">新令牌：auth_time = 现在</text>

      <line class="xd-s-line" x1="110" y1="366" x2="426" y2="366" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="270" y="359" text-anchor="middle">带新令牌重试同一调用</text>

      <line class="xd-s-line is-dash" x1="430" y1="410" x2="114" y2="410" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="270" y="403" text-anchor="middle">执行，返回结果</text>

      <text class="xd-s-sub" x="430" y="446" text-anchor="middle">带 act 声明的模仿身份：一律 403 · SECURITY_DENIED_008，重新验证也不行</text>
    </svg>
  </XdFigure>
</template>
