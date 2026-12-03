<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const layers = [
  { name: "客户端", body: "浏览器：?access_token=<令牌>（按 Bearer 处理）· .NET 与移动端：Authorization 头", brand: false },
  { name: "ASP.NET Core 提供", body: "SignalR：MapHub、Hub、IHubContext<THub>、分组、客户端库 · UseAuthentication / UseAuthorization · 背板或托管服务", brand: false },
  { name: "框架提供", body: "认证方案 XiHan → 内核的 ICredentialHandler（JWT、OpenID Connect、ApiKey）· PipelineBypassMetadata · HttpInvocation.CreateContext + IOperationInvoker · 消息订阅（竞争、广播）", brand: true },
  { name: "应用编写", body: "Hub 与连接登记 · IInvocationAuthenticationFilter 会话门禁 · 推送用的消息处理器", brand: false },
];
</script>

<template>
  <XdFigure caption="实时通信的分工：推送与连接用 SignalR 自己的能力，框架只负责认证衔接、在 Hub 里调用操作与跨实例送达事件" :min-width="760">
    <div class="xd-col xd-fill">
      <div v-for="layer in layers" :key="layer.name" class="xd-layer" :class="{ 'is-brand': layer.brand }">
        <span class="xd-layer-name">{{ layer.name }}</span>
        <span class="xd-layer-body">{{ layer.body }}</span>
      </div>
    </div>
  </XdFigure>
</template>
