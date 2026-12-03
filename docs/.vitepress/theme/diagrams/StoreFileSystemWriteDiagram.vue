<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="每个容器一个目录，内容、元数据与分片暂存分开放；写入先落临时文件、边写边计配额，再依次原子换上内容与元数据" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-group">
        <span class="xd-group-label">RootPath/&lt;容器&gt;/</span>
        <div class="xd-col">
          <div class="xd-box is-left">
            <span class="xd-title">data/&lt;键&gt;</span>
            <span class="xd-sub">对象内容，ETag 是 SHA-256</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">meta/&lt;键&gt;.json</span>
            <span class="xd-sub">内容类型、长度、自定义元数据</span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">uploads/&lt;上传标识&gt;/</span>
            <span class="xd-sub">分片暂存与 manifest.json</span>
          </div>
        </div>
      </div>
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">1. 写临时文件</span>
          <span class="xd-sub">与目标同目录，名字含 ~xihan-tmp-</span>
          <span class="xd-sub">逐段检查 MaxBlobBytes、预留 MaxTotalBytes</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-left">
          <span class="xd-title">2. 写元数据临时文件</span>
          <span class="xd-sub">IO 在配额锁外完成</span>
        </div>
        <span class="xd-arrow is-down" />
        <div class="xd-box is-brand is-left">
          <span class="xd-title">3. 锁内依次换上内容与元数据</span>
          <span class="xd-sub">覆盖：原子替换；不覆盖：由文件系统原子判定谁先占位</span>
          <span class="xd-sub">读取方要么看到旧对象，要么看到完整的新对象</span>
        </div>
        <span class="xd-note">失败或取消：临时文件删掉，预留原样退还；崩溃留下的临时文件下次启动时清掉</span>
      </div>
    </div>
  </XdFigure>
</template>
