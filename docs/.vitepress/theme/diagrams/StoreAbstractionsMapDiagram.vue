<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const groups = [
  { ns: "Keys", brand: false, types: ["ContainerName", "BlobKey"], note: "容器名与键的文法、保留前缀 .xihan" },
  { ns: "Blobs", brand: true, types: ["IBlobStore", "BlobUpload", "BlobPutOptions", "BlobRange", "BlobContent", "BlobMetadata"], note: "六个操作与读写的数据形状" },
  { ns: "Listing", brand: false, types: ["BlobQuery", "BlobPage"], note: "按前缀列举、续页标记" },
  { ns: "Multipart", brand: false, types: ["IBlobMultipartStore", "BlobMultipartUpload", "BlobPart", "BlobMultipart"], note: "分片上传与续传" },
  { ns: "Signing", brand: false, types: ["IBlobUrlSigner", "BlobUrlRequest", "BlobSignedUrl", "BlobUrlMethod"], note: "限时地址" },
  { ns: "Stores", brand: false, types: ["BlobStores", "BlobStoreDefinition", "IBlobStoreProvider", "BlobStoreSelection"], note: "命名实例与 Provider 扩展点" },
];
</script>

<template>
  <XdFigure caption="抽象包按职责分六个命名空间，根命名空间放能力 ID、错误码与消息键" :min-width="760">
    <div class="xd-col">
      <div class="xd-grid" style="--xd-cols: 3">
        <div v-for="group in groups" :key="group.ns" class="xd-group" :class="{ 'is-brand': group.brand }">
          <span class="xd-group-label">ObjectStorage.Abstractions.{{ group.ns }}</span>
          <div class="xd-col">
            <span v-for="type in group.types" :key="type" class="xd-tag" :class="{ 'is-brand': group.brand && type === 'IBlobStore' }">{{ type }}</span>
            <span class="xd-note">{{ group.note }}</span>
          </div>
        </div>
      </div>
      <div class="xd-box is-muted">
        <span class="xd-title">根命名空间</span>
        <span class="xd-sub">ObjectStorageCapabilities · ObjectStorageErrors · ObjectStorageMessages</span>
      </div>
    </div>
  </XdFigure>
</template>
