<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="Protocols.Http 从操作登记表与配置算出一张路由表，操作端点与 OpenAPI 文档都用它；请求进来后在 UseXiHan 的管道里按阶段绑定、校验、执行" :min-width="960">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">输入</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">操作登记表</span>
            <span class="xd-sub">Expose 含 Http，稳定性不是 Internal</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title"><code>XiHan:Protocols:Http</code></span>
            <span class="xd-sub">RoutePrefix · Routes · MaxRequestBodyBytes</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-brand is-left">
        <span class="xd-title"><code>HttpProtocolOptions.RouteFor</code></span>
        <span class="xd-sub">配置覆盖 → HttpRoute → 按操作 ID 推导</span>
        <span class="xd-sub">再加 RoutePrefix</span>
        <span class="xd-sub">同一条路由 → <code>PROTOCOLS_CONFLICT_002</code></span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title"><code>MapXiHanOperations()</code></span>
          <span class="xd-sub">每个操作一个端点，元数据带</span>
          <span class="xd-sub">操作描述 · 载荷绑定 · 响应写出</span>
        </div>
        <div class="xd-box is-left is-muted">
          <span class="xd-title"><code>MapXiHanOpenApi()</code></span>
          <span class="xd-sub">同一张路由表 + Schema → OpenAPI 3.1</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">请求在 UseXiHan() 的管道里</span>
        <div class="xd-col">
          <span class="xd-tag">Authorize：按契约的权限或策略判定</span>
          <span class="xd-tag">Validate：读请求体，路由值 &gt; 请求体 &gt; 查询串，按 Schema 校验</span>
          <span class="xd-tag">Handle：执行操作，create 201，其余 200</span>
          <span class="xd-tag">失败：宿主写 Problem Details</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
