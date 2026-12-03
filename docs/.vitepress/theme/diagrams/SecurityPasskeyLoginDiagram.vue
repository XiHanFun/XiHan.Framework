<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 100, title: "浏览器", sub: "navigator.credentials" },
  { x: 330, title: "应用端点", sub: "你的代码" },
  { x: 570, title: "WebAuthnCeremonies", sub: "Security.WebAuthn" },
  { x: 790, title: "应用的存储", sub: "挑战缓存 · 凭据表" },
];

type Message = { from: number; to: number; y: number; label: string; sub?: string; kind: "solid" | "dash" | "brand" };

const messages: Message[] = [
  { from: 0, to: 1, y: 86, label: "请求登录选项", kind: "solid" },
  { from: 1, to: 2, y: 122, label: "CreateAuthenticationOptions(allowed)", sub: "免用户名时 allowed 为空", kind: "brand" },
  { from: 1, to: 3, y: 174, label: "保存挑战", kind: "solid" },
  { from: 1, to: 0, y: 210, label: "选项 JSON", kind: "dash" },
  { from: 0, to: 1, y: 282, label: "credential.toJSON()", kind: "solid" },
  { from: 1, to: 3, y: 318, label: "取出挑战 · 按凭据 ID 找凭据", kind: "solid" },
  { from: 1, to: 2, y: 354, label: "VerifyAuthentication(…, stored, expectedUserHandle)", kind: "brand" },
  { from: 2, to: 1, y: 390, label: "WebAuthnVerifiedAssertion", sub: "所属用户的句柄 · 新的签名计数", kind: "dash" },
  { from: 1, to: 3, y: 442, label: "更新签名计数", kind: "solid" },
  { from: 1, to: 0, y: 478, label: "以 UserHandle 建立会话或签发令牌", kind: "brand" },
];

function lineClass(kind: Message["kind"]) {
  return kind === "dash" ? "xd-s-line is-dash" : kind === "brand" ? "xd-s-line is-brand" : "xd-s-line";
}

function endX(message: Message) {
  const to = lanes[message.to].x;
  return message.to > message.from ? to - 4 : to + 4;
}
</script>

<template>
  <XdFigure caption="认证仪式：认证器用私钥签一次性挑战，服务端按存储的公钥验签、核对凭据属于谁与签名计数，登录的用户取核对结果里的句柄" :min-width="900">
    <svg class="xd-svg" width="890" height="510" viewBox="0 0 890 510" role="img" aria-label="通行密钥登录时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 90" y="8" width="180" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="500" />
      </g>

      <g v-for="message in messages" :key="message.y">
        <line
          :class="lineClass(message.kind)"
          :x1="lanes[message.from].x"
          :y1="message.y"
          :x2="endX(message)"
          :y2="message.y"
          :marker-end="`url(#${message.kind === 'brand' ? arrowBrand : arrow})`"
        />
        <text class="xd-s-text" :x="(lanes[message.from].x + lanes[message.to].x) / 2" :y="message.y - 7" text-anchor="middle">{{ message.label }}</text>
        <text v-if="message.sub" class="xd-s-sub" :x="(lanes[message.from].x + lanes[message.to].x) / 2" :y="message.y + 16" text-anchor="middle">{{ message.sub }}</text>
      </g>

      <rect class="xd-s-plain" x="10" y="228" width="180" height="40" rx="6" />
      <text class="xd-s-text" x="100" y="245" text-anchor="middle">credentials.get</text>
      <text class="xd-s-sub" x="100" y="261" text-anchor="middle">用户选通行密钥并验证本人</text>
    </svg>
  </XdFigure>
</template>
