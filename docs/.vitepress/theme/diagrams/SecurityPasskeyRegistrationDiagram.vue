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
  { from: 0, to: 1, y: 86, label: "请求注册选项", kind: "solid" },
  { from: 1, to: 3, y: 122, label: "列出该用户已有的凭据", kind: "solid" },
  { from: 1, to: 2, y: 158, label: "CreateRegistrationOptions(user, existing)", kind: "brand" },
  { from: 2, to: 1, y: 194, label: "WebAuthnCreationOptions", sub: "含一次性挑战", kind: "dash" },
  { from: 1, to: 3, y: 238, label: "保存挑战（时限不短于 Timeout）", kind: "solid" },
  { from: 1, to: 0, y: 274, label: "选项 JSON", kind: "dash" },
  { from: 0, to: 1, y: 346, label: "credential.toJSON()", kind: "solid" },
  { from: 1, to: 3, y: 382, label: "取出挑战即删", kind: "solid" },
  { from: 1, to: 2, y: 418, label: "VerifyRegistration(response, challenge)", kind: "brand" },
  { from: 2, to: 1, y: 454, label: "WebAuthnRegisteredCredential", sub: "凭据 ID · 公钥 · 签名计数", kind: "dash" },
  { from: 1, to: 3, y: 506, label: "存凭据与所属用户的句柄", sub: "凭据 ID 已存在就拒绝", kind: "brand" },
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
  <XdFigure caption="注册仪式：服务端生成选项并保存挑战，浏览器让认证器建出密钥对，服务端取回挑战核对响应，应用存下公钥与所属用户" :min-width="900">
    <svg class="xd-svg" width="890" height="550" viewBox="0 0 890 550" role="img" aria-label="通行密钥注册时序">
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
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="540" />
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

      <rect class="xd-s-plain" x="10" y="292" width="180" height="40" rx="6" />
      <text class="xd-s-text" x="100" y="309" text-anchor="middle">credentials.create</text>
      <text class="xd-s-sub" x="100" y="325" text-anchor="middle">指纹、面容或 PIN 验证本人</text>
    </svg>
  </XdFigure>
</template>
