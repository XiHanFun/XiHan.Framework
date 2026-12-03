<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 90, title: "第三方平台", sub: "支付 · 短信 · 物流" },
  { x: 290, title: "/webhooks/{kind}", sub: "不经内核管道" },
  { x: 480, title: "存储", sub: "IInboundWebhookStore" },
  { x: 650, title: "接收方", sub: "IWebhookReceiver" },
  { x: 820, title: "内核管道", sub: "内部操作" },
];
</script>

<template>
  <XdFigure caption="入站 Webhook：先挡住不认识的类型、来源与超大请求体，原始报文写进存储后才交给接收方验签，通过后以服务身份调用内部操作，最后由接收方按对方的格式应答" :min-width="920">
    <svg class="xd-svg" width="900" height="600" viewBox="0 0 900 600" role="img" aria-label="入站 Webhook 时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 78" y="8" width="156" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="590" />
      </g>

      <line class="xd-s-line is-brand" x1="90" y1="88" x2="286" y2="88" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="190" y="82" text-anchor="middle">POST /webhooks/payment</text>
      <text class="xd-s-sub" x="190" y="104" text-anchor="middle">表单 / 文本 / JSON + 签名头</text>

      <rect class="xd-s-plain" x="300" y="116" width="250" height="80" rx="6" />
      <text class="xd-s-text" x="310" y="134">未在服务状态 → 503</text>
      <text class="xd-s-text" x="310" y="152">类型没有接收方 → 404</text>
      <text class="xd-s-text" x="310" y="170">来源钩子不放行 → 403（不读请求体）</text>
      <text class="xd-s-text" x="310" y="188">请求体超接收方上限 → 400</text>

      <line class="xd-s-line" x1="290" y1="222" x2="476" y2="222" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="385" y="216" text-anchor="middle">SaveAsync（原始报文）</text>
      <text class="xd-s-sub" x="385" y="238" text-anchor="middle">写不下 → 503，不验签不处理</text>

      <line class="xd-s-line" x1="290" y1="272" x2="646" y2="272" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="470" y="266" text-anchor="middle">VerifyAsync（按原始字节）</text>
      <line class="xd-s-line is-dash" x1="650" y1="296" x2="484" y2="296" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="567" y="290" text-anchor="middle">回写验签结果</text>

      <line class="xd-s-line" x1="290" y1="330" x2="646" y2="330" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="470" y="324" text-anchor="middle">DispatchAsync → WebhookDispatch</text>
      <text class="xd-s-sub" x="470" y="346" text-anchor="middle">Defer：放进后台队列，立即应答</text>

      <line class="xd-s-line is-brand" x1="650" y1="384" x2="816" y2="384" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="735" y="378" text-anchor="middle">Invoke(操作 ID)</text>
      <text class="xd-s-sub" x="735" y="400" text-anchor="middle">主体 Webhook / {kind}</text>
      <text class="xd-s-sub" x="735" y="416" text-anchor="middle">关联 ID = 报文 Id</text>
      <line class="xd-s-line is-dash" x1="820" y1="444" x2="654" y2="444" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="735" y="438" text-anchor="middle">Result + 响应</text>

      <line class="xd-s-line is-dash" x1="650" y1="474" x2="484" y2="474" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="567" y="468" text-anchor="middle">回写处理结果（第几次、业务键）</text>

      <line class="xd-s-line" x1="650" y1="518" x2="94" y2="518" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="370" y="512" text-anchor="middle">WriteAckAsync(WebhookAck)</text>
      <text class="xd-s-sub" x="370" y="534" text-anchor="middle">验签失败也由它应答：状态码与正文按对方的格式</text>
      <text class="xd-s-sub" x="370" y="566" text-anchor="middle">重放：WebhookReplayer 从存储取原始报文，重新验签、派发，第几次加一</text>
    </svg>
  </XdFigure>
</template>
