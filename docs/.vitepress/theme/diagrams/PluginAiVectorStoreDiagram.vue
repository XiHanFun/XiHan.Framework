<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="本包把 IKnowledgeStore 的四个操作翻成 VectorStore 的集合操作；文档过滤下推到向量库，元数据过滤多取几倍后在进程内完成" :min-width="820">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">UpsertAsync</span>
          <span class="xd-sub">建集合（不存在时）后批量写入</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">DeleteAsync · TrimAsync</span>
          <span class="xd-sub">按条件分页取键，每页 500 个再按键删</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">SearchAsync</span>
          <span class="xd-sub">DocumentIds：OR 表达式下推</span>
          <span class="xd-sub">Metadata：取 top × 4 后进程内过滤</span>
          <span class="xd-sub">MinScore、降序、取前 top</span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-box is-brand is-left">
        <span class="xd-title">VectorDataKnowledgeStore</span>
        <span class="xd-sub">异常 → <code>AI_UNAVAILABLE_002</code></span>
        <span class="xd-sub">reason 只写异常类型</span>
        <span class="xd-sub">健康项 <code>ai.vectordata.store</code></span>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-group">
        <span class="xd-group-label">VectorStore 集合 · KnowledgeVectorRecord</span>
        <div class="xd-col">
          <div class="xd-box is-left"><code>Key</code> Guid：RecordId 的 SHA-256 前 16 字节</div>
          <div class="xd-box is-left"><code>RecordId</code> &lt;文档&gt;#&lt;序号&gt;</div>
          <div class="xd-box is-left"><code>DocumentId</code> · <code>ChunkIndex</code> 可过滤</div>
          <div class="xd-box is-left"><code>Text</code> · <code>Metadata</code>（JSON）</div>
          <div class="xd-box is-left"><code>Vector</code> 维度 = Dimensions，余弦</div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
