<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="命名实例来自配置或运行期定义，BlobStores 按 Provider 名交给对应工厂建出，同名同定义复用，定义变了换新实例" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">配置</span>
          <span class="xd-sub"><code>XiHan:ObjectStorage:Stores:&lt;名称&gt;</code></span>
          <span class="xd-sub">Provider 键 + 其余设置</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">运行期定义</span>
          <span class="xd-sub"><code>GetOrAddAsync(BlobStoreDefinition)</code></span>
          <span class="xd-sub">来自应用库，如按租户</span>
        </div>
      </div>
      <span class="xd-arrow is-long" />
      <div class="xd-box is-brand">
        <span class="xd-title">BlobStores</span>
        <span class="xd-sub">名称 <code>^[a-z0-9][a-z0-9-]{0,63}$</code></span>
        <span class="xd-sub">上限 StoreMaxCount（缺省 64）</span>
        <span class="xd-sub">建出即探测，之后定时探测</span>
      </div>
      <span class="xd-arrow-label">按 Provider<span class="xd-arrow is-long" /></span>
      <div class="xd-col">
        <div class="xd-group">
          <span class="xd-group-label">IBlobStoreProvider</span>
          <div class="xd-col">
            <span class="xd-tag">filesystem</span>
            <span class="xd-tag">s3</span>
            <span class="xd-tag">应用自己的 Provider</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-col">
        <div class="xd-box">
          <span class="xd-title">archive</span>
          <span class="xd-sub">IBlobStore</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">tenant-42</span>
          <span class="xd-sub">IBlobStore（S3 还是签名器）</span>
        </div>
        <span class="xd-note">健康项 objectstorage.store.&lt;名称&gt;</span>
      </div>
    </div>
  </XdFigure>
</template>
