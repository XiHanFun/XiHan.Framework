<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="一个源生成上下文登记一次类型，分别交给 HTTP 解析链、领域事件与缓存；生成器在编译期核对漏登记的类型" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box is-brand is-left">
          <span class="xd-title">ShopJsonContext</span>
          <span class="xd-sub"><code>[JsonSerializable(typeof(…))]</code></span>
          <span class="xd-sub">编译期生成 JsonTypeInfo</span>
        </div>
        <div class="xd-box is-muted is-left">
          <span class="xd-title">Kernel.Generators</span>
          <span class="xd-sub">操作的请求与响应没登记：XHG002</span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">HTTP 端点与操作</span>
          <span class="xd-sub"><code>TypeInfoResolverChain.Insert(0, ctx)</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">领域事件</span>
          <span class="xd-sub"><code>AddDomainEvent&lt;T&gt;(…, ctx.T, …)</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">共享缓存的值</span>
          <span class="xd-sub">登记 <code>JsonSerializerOptions</code>，框架组件的类型并在其后</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">应用代码自己序列化</span>
          <span class="xd-sub"><code>JsonSerializer.Serialize(value, ctx.T)</code></span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-col">
        <div class="xd-box">
          <span class="xd-title">不走反射序列化</span>
          <span class="xd-sub xd-good">可 Native AOT 发布</span>
          <span class="xd-sub">启动更快、裁剪更安全</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
