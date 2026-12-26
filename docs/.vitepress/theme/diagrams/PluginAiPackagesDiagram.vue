<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="应用只面对 AI.Abstractions 的契约；模型、向量库与外部 MCP 服务由 Provider 包按能力接入，向量库连接器由应用自己登记" :min-width="920">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">应用代码</span>
        <span class="xd-layer-body"><code>IAIChat</code> · <code>IKnowledgeIngestor</code> · <code>IKnowledgeRetriever</code> · <code>IRagPromptAugmenter</code> · 声明 <code>Expose.Ai</code> 的操作</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-layer is-brand">
        <span class="xd-layer-name">AI.Abstractions</span>
        <span class="xd-layer-body"><code>AIToolsFeature</code> 提供 <code>ai.tools@1</code>：Provider 目录、提示词目录、工具目录、护栏、切块、摄入与检索流水线</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-box xd-fill is-left">
          <span class="xd-title">AI.OpenAI</span>
          <span class="xd-sub">提供 <code>ai.chat@1</code>、<code>ai.embedding@1</code></span>
          <span class="xd-sub">工厂 Kind：<code>openai</code></span>
        </div>
        <div class="xd-box xd-fill is-left">
          <span class="xd-title">AI.VectorData</span>
          <span class="xd-sub">提供 <code>ai.knowledge@1</code></span>
          <span class="xd-sub"><code>IKnowledgeStore</code> → <code>VectorStore</code></span>
        </div>
        <div class="xd-box xd-fill is-left">
          <span class="xd-title">AI.Mcp</span>
          <span class="xd-sub">提供 <code>ai.mcp@1</code></span>
          <span class="xd-sub"><code>McpToolSession</code> → <code>ExtraTools</code></span>
        </div>
        <div class="xd-box xd-fill is-left is-muted">
          <span class="xd-title">自写 Provider</span>
          <span class="xd-sub"><code>IChatClientFactory</code> · <code>IEmbeddingGeneratorFactory</code></span>
          <span class="xd-sub"><code>IKnowledgeStore</code> · <code>IAIGuardrail</code></span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row is-top">
        <div class="xd-box xd-fill is-muted">
          <span class="xd-title">OpenAI 兼容端点</span>
          <span class="xd-sub">OpenAI 官方端点，或 Ollama、vLLM 等兼容服务</span>
        </div>
        <div class="xd-box xd-fill is-muted">
          <span class="xd-title">向量库连接器</span>
          <span class="xd-sub">应用登记的 <code>VectorStore</code></span>
        </div>
        <div class="xd-box xd-fill is-muted">
          <span class="xd-title">外部 MCP 服务</span>
          <span class="xd-sub">别人提供的工具</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
