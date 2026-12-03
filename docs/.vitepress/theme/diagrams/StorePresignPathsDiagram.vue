<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个 IBlobUrlSigner 两条路：S3 在本地签出直连存储的地址，文件系统由宿主签 HMAC 地址、经 MapXiHanBlobs 的端点代收发" :min-width="760">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted">
          <span class="xd-title">应用端点</span>
          <span class="xd-sub"><code>signer.SignAsync(…)</code></span>
        </div>
        <span class="xd-arrow-label">BlobSignedUrl<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-muted">
          <span class="xd-title">客户端</span>
          <span class="xd-sub">按 Url、Method、Headers 发请求</span>
        </div>
        <span class="xd-fill" />
      </div>
      <div class="xd-grid" style="--xd-cols: 2">
        <div class="xd-group is-brand">
          <span class="xd-group-label">S3：原生签名</span>
          <div class="xd-row">
            <div class="xd-box is-brand">
              <span class="xd-title">SDK 本地签名</span>
              <span class="xd-sub">签名 V4，不发网络请求</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">S3 端点</span>
              <span class="xd-sub">客户端直连，内容不经应用</span>
            </div>
          </div>
          <span class="xd-note">端点是 http 时按 http 签；命名实例签出的地址指向该实例的端点</span>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">文件系统：宿主代收发（HostedBlobUrlFeature）</span>
          <div class="xd-row">
            <div class="xd-box">
              <span class="xd-title">HMAC-SHA256</span>
              <span class="xd-sub">SignedUrls:Secret，无状态</span>
            </div>
            <span class="xd-arrow" />
            <div class="xd-box">
              <span class="xd-title">MapXiHanBlobs</span>
              <span class="xd-sub">验签后读写 IBlobStore</span>
            </div>
          </div>
          <span class="xd-note">持有同一密钥的多个实例互认；下载响应带 CSP 沙箱与 nosniff</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
