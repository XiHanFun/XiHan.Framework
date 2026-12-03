<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="Hosting.AspNetCore 的组成：协议适配器建在它的桥接与端点约定之上，它自己只依赖内核与三个抽象包" :min-width="860">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">协议适配器</span>
        <span class="xd-layer-body">Protocols.Http · Protocols.Grpc · Protocols.Mcp · Protocols.CloudEvents · Protocols.Webhooks</span>
      </div>
      <div class="xd-group is-brand">
        <span class="xd-group-label">XiHan.Framework.Hosting.AspNetCore</span>
        <div class="xd-grid" style="--xd-cols: 5">
          <div class="xd-box is-left is-brand">
            <span class="xd-title">请求桥接</span>
            <span class="xd-sub"><code>AddXiHan</code> · <code>UseXiHan</code></span>
            <span class="xd-sub"><code>HttpInvocation</code></span>
            <span class="xd-sub"><code>ProblemResponse</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">端点约定</span>
            <span class="xd-sub"><code>RequireXiHan*</code></span>
            <span class="xd-sub"><code>PipelineBypassMetadata</code></span>
            <span class="xd-sub">载荷绑定与响应写出委托</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">探针</span>
            <span class="xd-sub"><code>MapXiHanHealth</code></span>
            <span class="xd-sub"><code>MapXiHanHealthDetails</code></span>
            <span class="xd-sub"><code>HealthResponse</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">认证方案 XiHan</span>
            <span class="xd-sub"><code>AddAuthentication().AddXiHan</code></span>
            <span class="xd-sub"><code>QueryTokenPaths</code></span>
            <span class="xd-sub"><code>IInvocationAuthenticationFilter</code></span>
          </div>
          <div class="xd-box is-left is-muted">
            <span class="xd-title">预签名地址（可选特性）</span>
            <span class="xd-sub"><code>HostedBlobUrlFeature</code></span>
            <span class="xd-sub"><code>MapXiHanBlobs</code></span>
            <span class="xd-sub"><code>objectstorage.presign@1</code></span>
          </div>
        </div>
      </div>
      <div class="xd-layer">
        <span class="xd-layer-name">依赖</span>
        <span class="xd-layer-body">Kernel · Security.Abstractions · Localization.Abstractions · ObjectStorage.Abstractions · 共享框架 Microsoft.AspNetCore.App</span>
      </div>
    </div>
  </XdFigure>
</template>
