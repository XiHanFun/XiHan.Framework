<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="Provider 目录按名字取配置、按 Kind 找工厂；Kind 为 openai 的由本包创建客户端，按名缓存到失效为止" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-box is-left">
        <span class="xd-title"><code>XiHan:AI:Providers:&lt;名字&gt;</code></span>
        <span class="xd-sub">Kind = openai</span>
        <span class="xd-sub">Endpoint · ApiKey</span>
        <span class="xd-sub">ChatModel · EmbeddingModel</span>
        <span class="xd-sub">EmbeddingDimensions · TimeoutSeconds</span>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-brand is-left">
        <span class="xd-title">IAIProviderCatalog</span>
        <span class="xd-sub">ResolveChatClient(名字)</span>
        <span class="xd-sub">ResolveEmbeddingGenerator(名字)</span>
        <span class="xd-sub">每个名字一个实例，Invalidate 后重建</span>
      </div>
      <span class="xd-arrow-label">按 Kind<span class="xd-arrow" /></span>
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">OpenAIChatClientFactory</span>
          <span class="xd-sub">缺 ChatModel → <code>ai.provider.invalid</code></span>
          <span class="xd-sub"><code>AsIChatClient()</code> + <code>UseFunctionInvocation()</code></span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">OpenAIEmbeddingGeneratorFactory</span>
          <span class="xd-sub">缺 EmbeddingModel → <code>ai.provider.invalid</code></span>
          <span class="xd-sub"><code>AsIEmbeddingGenerator(EmbeddingDimensions)</code></span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-box is-left">
        <span class="xd-title">OpenAIClient</span>
        <span class="xd-sub">NetworkTimeout = TimeoutSeconds</span>
        <span class="xd-sub">空 ApiKey 用占位凭据</span>
        <span class="xd-sub">有 IHttpClientFactory 时</span>
        <span class="xd-sub">走 HttpClient <code>xihan.ai.openai</code></span>
      </div>
    </div>
  </XdFigure>
</template>
