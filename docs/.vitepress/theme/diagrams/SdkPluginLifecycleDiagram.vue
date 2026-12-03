<script setup lang="ts">
import { useId } from "vue";
import XdFigure from "../components/XdFigure.vue";

// 一页可能放几张 SVG 图，marker 的 id 必须各不相同
const uid = useId();
const arrow = `${uid}-arrow`;
const arrowBrand = `${uid}-arrow-brand`;

const hostX = 150;
const pluginX = 590;

// dir：toPlugin 为宿主发往插件，toHost 为插件发往宿主；brand 标出运行期的调用与回调
const messages = [
  { y: 104, dir: "toPlugin", label: "启动进程：XIHAN_PLUGIN_* 环境变量，stdin 保持打开" },
  { y: 198, dir: "toHost", label: "stdout 握手行", mono: "xihan-plugin/1 <network> <address>" },
  { y: 236, dir: "toPlugin", label: "Handshake：协商协议版本，核对清单 → Resolved" },
  { y: 276, dir: "toPlugin", label: "Configure：配置节、授予的权限、绑定 → Configured" },
  { y: 316, dir: "toPlugin", label: "Start：求一次健康 → Ready / Degraded" },
  { y: 356, dir: "toPlugin", label: "Invoke / HandleEvent / Health", brand: true },
  { y: 396, dir: "toHost", label: "Host.Invoke / Host.Publish 回调", brand: true },
  { y: 436, dir: "toPlugin", label: "Stop，或 stdin 关闭、SIGTERM" },
];
</script>

<template>
  <XdFigure caption="进程外插件的一生：宿主启动进程、读握手行，按固定次序配置与启动，之后双向调用都带会话令牌，停止时插件在宽限内以退出码 0 退出" :min-width="760">
    <svg class="xd-svg" width="740" height="510" viewBox="0 0 740 510" role="img" aria-label="进程外插件的启动、握手、调用与停止时序">
      <defs>
        <marker :id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head" d="M0,0 L10,5 L0,10 z" />
        </marker>
        <marker :id="arrowBrand" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" orient="auto-start-reverse">
          <path class="xd-s-head is-brand" d="M0,0 L10,5 L0,10 z" />
        </marker>
      </defs>

      <rect class="xd-s-box" :x="hostX - 120" y="12" width="240" height="56" rx="6" />
      <text class="xd-s-title" :x="hostX" y="36" text-anchor="middle">.NET 宿主</text>
      <text class="xd-s-sub" :x="hostX" y="56" text-anchor="middle">Plugins.OutOfProcess</text>

      <rect class="xd-s-brand" :x="pluginX - 120" y="12" width="240" height="56" rx="6" />
      <text class="xd-s-title" :x="pluginX" y="36" text-anchor="middle">插件进程</text>
      <text class="xd-s-sub" :x="pluginX" y="56" text-anchor="middle">SDK 的插件运行时</text>

      <line class="xd-s-line is-dash" :x1="hostX" y1="68" :x2="hostX" y2="498" />
      <line class="xd-s-line is-dash" :x1="pluginX" y1="68" :x2="pluginX" y2="498" />

      <rect class="xd-s-plain" :x="pluginX - 130" y="118" width="260" height="32" rx="4" />
      <text class="xd-s-sub" :x="pluginX" y="139" text-anchor="middle">核对清单与声明，监听本机端点</text>

      <g v-for="message in messages" :key="message.y">
        <text class="xd-s-text" :x="(hostX + pluginX) / 2" :y="message.y - (message.mono ? 22 : 8)" text-anchor="middle">{{ message.label }}</text>
        <text v-if="message.mono" class="xd-s-mono" :x="(hostX + pluginX) / 2" :y="message.y - 6" text-anchor="middle">{{ message.mono }}</text>
        <line
          :class="['xd-s-line', { 'is-brand': message.brand }]"
          :x1="message.dir === 'toPlugin' ? hostX : pluginX"
          :y1="message.y"
          :x2="message.dir === 'toPlugin' ? pluginX - 4 : hostX + 4"
          :y2="message.y"
          :marker-end="`url(#${message.brand ? arrowBrand : arrow})`"
        />
      </g>

      <rect class="xd-s-plain" :x="pluginX - 130" y="456" width="260" height="36" rx="4" />
      <text class="xd-s-sub" :x="pluginX" y="479" text-anchor="middle">按规范的时限收尾，退出码 0</text>
    </svg>
  </XdFigure>
</template>
