<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="业务代码只认三个契约与命名实例注册表；装配哪个存储包，决定缺省实例落在本地目录还是 S3" :min-width="760">
    <div class="xd-col">
      <div class="xd-box is-muted">
        <span class="xd-title">业务代码（操作、端点、作业）</span>
        <span class="xd-sub">注入契约，不引用任何存储 SDK</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-grid" style="--xd-cols: 4">
        <div class="xd-box is-brand">
          <span class="xd-title"><code>IBlobStore</code></span>
          <span class="xd-sub">objectstorage.blob@1</span>
          <span class="xd-sub">读写删、列举、范围读取</span>
        </div>
        <div class="xd-box">
          <span class="xd-title"><code>IBlobMultipartStore</code></span>
          <span class="xd-sub">objectstorage.multipart@1</span>
          <span class="xd-sub">分片上传、断点续传</span>
        </div>
        <div class="xd-box">
          <span class="xd-title"><code>IBlobUrlSigner</code></span>
          <span class="xd-sub">objectstorage.presign@1</span>
          <span class="xd-sub">限时地址、客户端直传直下</span>
        </div>
        <div class="xd-box">
          <span class="xd-title"><code>BlobStores</code></span>
          <span class="xd-sub">命名实例注册表</span>
          <span class="xd-sub">按名取用多个存储</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-grid" style="--xd-cols: 3">
        <div class="xd-group">
          <span class="xd-group-label">ObjectStorage.FileSystem · role: default</span>
          <div class="xd-col">
            <span class="xd-tag is-brand">blob</span>
            <span class="xd-tag">multipart（暂存目录）</span>
            <span class="xd-note">命名实例 Provider：filesystem</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">ObjectStorage.S3 · role: provider</span>
          <div class="xd-col">
            <span class="xd-tag is-brand">blob</span>
            <span class="xd-tag">multipart（原生）</span>
            <span class="xd-tag">presign（签名 V4）</span>
            <span class="xd-note">命名实例 Provider：s3</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">Hosting.AspNetCore · HostedBlobUrlFeature</span>
          <div class="xd-col">
            <span class="xd-tag">presign（宿主代收发）</span>
            <span class="xd-note">给没有原生签名的文件系统存储签地址，端点经 MapXiHanBlobs 收发</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
