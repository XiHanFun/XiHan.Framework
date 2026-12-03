<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="知识库两条路径：摄入把文档切块、嵌入后写进向量集合并裁掉多余的旧块；问答先嵌入问题检索相似块，再把它们拼进提示词交给聊天" :min-width="860">
    <div class="xd-col">
      <div class="xd-group">
        <span class="xd-group-label">摄入 · IKnowledgeIngestor.IngestAsync</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">文档</span>
            <span class="xd-sub">DocumentId · Text · Metadata</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">切块</span>
            <span class="xd-sub">IChunkingStrategy</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">嵌入</span>
            <span class="xd-sub">每篇文档一次批量调用</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">核对维度</span>
            <span class="xd-sub">等于 Dimensions</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">UpsertAsync</span>
            <span class="xd-sub">ID：&lt;文档&gt;#&lt;序号&gt;</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">TrimAsync</span>
            <span class="xd-sub">删序号 ≥ 新块数的旧块</span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand">
          <span class="xd-title">向量集合 · IKnowledgeStore</span>
          <span class="xd-sub">集合：请求指定的，否则 <code>Collection</code>，租户内为 <code>Collection.&lt;租户&gt;</code></span>
        </div>
        <span class="xd-arrow is-up" />
      </div>
      <div class="xd-group">
        <span class="xd-group-label">问答 · IKnowledgeRetriever + IRagPromptAugmenter + IAIChat</span>
        <div class="xd-row">
          <div class="xd-box">
            <span class="xd-title">问题</span>
            <span class="xd-sub">KnowledgeQuery</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">嵌入问题</span>
            <span class="xd-sub">同一嵌入 Provider</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box is-brand">
            <span class="xd-title">SearchAsync</span>
            <span class="xd-sub">Top · Filter · MinScore</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">RetrievedChunk</span>
            <span class="xd-sub">按 Score 降序</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">Augment</span>
            <span class="xd-sub">编号片段 + 问题</span>
          </div>
          <span class="xd-arrow" />
          <div class="xd-box">
            <span class="xd-title">CompleteAsync</span>
            <span class="xd-sub">带引用 [n] 的回答</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
