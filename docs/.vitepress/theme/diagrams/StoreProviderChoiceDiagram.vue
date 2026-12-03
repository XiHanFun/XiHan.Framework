<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="文件系统与 S3 实现同一组契约，业务代码不变；差别在部署形态、配额、预签名方式与 AOT" :min-width="720">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>ObjectStorage.FileSystem</th>
          <th>ObjectStorage.S3</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>装配方式</td>
          <td>默认实现，<code>Profiles.Full</code> 已装配</td>
          <td>显式 Provider，装上即顶替文件系统</td>
        </tr>
        <tr>
          <td>部署</td>
          <td><span class="xd-good">单实例</span>；多进程共享目录时配额只是近似</td>
          <td><span class="xd-good">多实例</span>，存储与应用分离</td>
        </tr>
        <tr>
          <td>不覆盖写入的原子性</td>
          <td>文件系统原子改名判定谁先占住</td>
          <td>条件写入 <code>If-None-Match: *</code>，先探明服务认不认</td>
        </tr>
        <tr>
          <td>容量控制</td>
          <td><code>MaxTotalBytes</code>、<code>MaxBlobBytes</code></td>
          <td><span class="xd-mid">无</span>，由桶策略管理</td>
        </tr>
        <tr>
          <td>分片上传</td>
          <td>暂存在 <code>uploads/</code>，过期自动清理</td>
          <td>原生 multipart，靠桶的生命周期规则清理</td>
        </tr>
        <tr>
          <td>预签名</td>
          <td><span class="xd-mid">宿主代收发</span>，内容经过应用</td>
          <td><span class="xd-good">原生签名</span>，客户端直连存储</td>
        </tr>
        <tr>
          <td>列举条目</td>
          <td>带内容类型与自定义元数据</td>
          <td>只有键、长度、ETag 与修改时间</td>
        </tr>
        <tr>
          <td>Native AOT</td>
          <td><span class="xd-good">兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
        </tr>
        <tr>
          <td>适合</td>
          <td>开发、测试、单机部署、挂共享卷的小规模部署</td>
          <td>生产、多实例、大文件直传直下、按租户分桶</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
