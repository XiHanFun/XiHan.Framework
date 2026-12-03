<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="UseXiHan 把路由匹配之后的请求接进内核管道：绕过管道的端点直接执行，其余请求建调用上下文、走完十一个阶段，失败时由宿主写 Problem Details" :min-width="880">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">Kestrel</span>
          <span class="xd-sub">HTTP 请求</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted">
          <span class="xd-title">ASP.NET Core 中间件</span>
          <span class="xd-sub">UseForwardedHeaders · UseStaticFiles · 路由匹配</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-brand">
          <span class="xd-title"><code>UseXiHan()</code></span>
          <span class="xd-sub">每个请求一次</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box">
          <span class="xd-title">端点带 <code>PipelineBypassMetadata</code>？</span>
          <span class="xd-sub">是：直接执行（探针、OpenAPI、gRPC、标注过的 Hub）</span>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-arrow is-down" />
        <span class="xd-note">否</span>
      </div>
      <div class="xd-row is-top">
        <div class="xd-box">
          <span class="xd-title">应用在服务状态？</span>
          <span class="xd-sub">否：503 <code>KERNEL_UNAVAILABLE_001</code></span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-left">
          <span class="xd-title"><code>HttpInvocation.CreateContext</code></span>
          <span class="xd-sub">traceparent · baggage · xihan-deadline / grpc-timeout</span>
          <span class="xd-sub">Accept-Language → 区域 · Authorization → 凭据</span>
          <span class="xd-sub">端点的授权要求 · 操作描述与载荷绑定器</span>
        </div>
        <span class="xd-arrow" />
        <div class="xd-group is-brand">
          <span class="xd-group-label">内核管道</span>
          <div class="xd-col">
            <span class="xd-tag">Ingress → … → Authorize</span>
            <span class="xd-tag">Validate：绑定载荷、校验</span>
            <span class="xd-tag">… → Handle：其余中间件与端点</span>
            <span class="xd-tag">Egress</span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-arrow is-down" />
      </div>
      <div class="xd-row">
        <div class="xd-box is-left">
          <span class="xd-title">成功</span>
          <span class="xd-sub">端点写什么就是什么</span>
          <span class="xd-sub">幂等回放时按记录的响应重写</span>
        </div>
        <div class="xd-box is-left is-brand">
          <span class="xd-title">失败且响应还没开始写</span>
          <span class="xd-sub">Problem Details，状态码按 KIND</span>
          <span class="xd-sub">按需带 WWW-Authenticate、Retry-After、Content-Language</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
