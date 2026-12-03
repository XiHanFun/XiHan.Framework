<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const lanes = [
  { x: 110, title: "宿主管道", sub: "调用方 · 消息派发" },
  { x: 380, title: "OutOfProcessPluginHost", sub: "Plugins.OutOfProcess" },
  { x: 650, title: "插件进程", sub: "任意语言 · gRPC 服务端" },
];
</script>

<template>
  <XdFigure caption="进程外插件从启动到服务：宿主带会话令牌起进程，读 stdout 的握手行后连上去握手、配置、启动；之后调用、投递与回调都带同一个令牌" :min-width="780">
    <svg class="xd-svg" width="760" height="560" viewBox="0 0 760 560" role="img" aria-label="进程外插件握手与调用时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <g v-for="lane in lanes" :key="lane.title">
        <rect class="xd-s-box" :x="lane.x - 95" y="8" width="190" height="44" rx="6" />
        <text class="xd-s-title" :x="lane.x" y="27" text-anchor="middle">{{ lane.title }}</text>
        <text class="xd-s-sub" :x="lane.x" y="44" text-anchor="middle">{{ lane.sub }}</text>
        <line class="xd-s-line is-dash" :x1="lane.x" y1="52" :x2="lane.x" y2="550" />
      </g>

      <line class="xd-s-line" x1="380" y1="84" x2="646" y2="84" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="78" text-anchor="middle">启动进程（工作目录 = 插件目录）</text>
      <text class="xd-s-mono" x="515" y="100" text-anchor="middle">XIHAN_PLUGIN_SESSION · HOST_ADDRESS …</text>

      <line class="xd-s-line is-dash" x1="650" y1="128" x2="384" y2="128" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="122" text-anchor="middle">stdout 握手行</text>
      <text class="xd-s-mono" x="515" y="144" text-anchor="middle">xihan-plugin/1 &lt;network&gt; &lt;address&gt;</text>

      <line class="xd-s-line is-brand" x1="380" y1="176" x2="646" y2="176" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="515" y="170" text-anchor="middle">Handshake</text>
      <line class="xd-s-line is-dash" x1="650" y1="200" x2="384" y2="200" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-sub" x="515" y="216" text-anchor="middle">协议版本 · 清单原文 · 操作 · 订阅 · 消息目录</text>

      <line class="xd-s-line" x1="380" y1="246" x2="646" y2="246" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="240" text-anchor="middle">Configure（配置节 JSON、绑定）</text>

      <line class="xd-s-line" x1="380" y1="280" x2="646" y2="280" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="274" text-anchor="middle">Start → Ready / Degraded</text>

      <line class="xd-s-line is-dash" x1="650" y1="314" x2="384" y2="314" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="308" text-anchor="middle">WatchHealth 推送（断开后轮询 Health）</text>

      <line class="xd-s-line is-brand" x1="110" y1="356" x2="376" y2="356" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-text" x="245" y="350" text-anchor="middle">调用代理操作 / 投递消息</text>
      <line class="xd-s-line is-brand" x1="380" y1="356" x2="646" y2="356" :marker-end="`url(#${arrowBrand})`" />
      <text class="xd-s-mono" x="515" y="350" text-anchor="middle">Invoke / HandleEvent</text>
      <text class="xd-s-sub" x="515" y="372" text-anchor="middle">元数据：traceparent · deadline · baggage</text>

      <line class="xd-s-line is-dash" x1="650" y1="408" x2="384" y2="408" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-mono" x="515" y="402" text-anchor="middle">Host.Invoke / Host.Publish</text>
      <text class="xd-s-sub" x="515" y="424" text-anchor="middle">回调：会话令牌 + 清单声明且已授予的权限</text>
      <line class="xd-s-line is-dash" x1="380" y1="408" x2="114" y2="408" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="245" y="402" text-anchor="middle">以插件身份走完整管道</text>

      <line class="xd-s-line" x1="380" y1="466" x2="646" y2="466" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="460" text-anchor="middle">Stop（宽限秒数、原因）→ Draining</text>
      <line class="xd-s-line" x1="380" y1="508" x2="646" y2="508" :marker-end="`url(#${arrow})`" />
      <text class="xd-s-text" x="515" y="502" text-anchor="middle">关闭 stdin → 插件自行退出</text>
      <text class="xd-s-sub" x="515" y="530" text-anchor="middle">超时先发终止信号，再终止进程树</text>
    </svg>
  </XdFigure>
</template>
