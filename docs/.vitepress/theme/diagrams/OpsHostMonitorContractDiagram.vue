<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="IHostMonitor 的七个方法按取值方式分三类：硬件信息首次读后缓存，容量类每次当场读，使用率与速率取后台采样的差值" :min-width="760">
    <div class="xd-col">
      <div class="xd-box is-brand">
        <span class="xd-title">IHostMonitor（单例）</span>
        <span class="xd-sub">七个 <code>ReadXxxAsync(CancellationToken)</code>，各返回一份不可变记录；读不到的项为 <code>null</code>，列表读不到为空列表</span>
      </div>
      <div class="xd-grid" style="--xd-cols: 3">
        <div class="xd-group">
          <span class="xd-group-label">首次读取后缓存</span>
          <div class="xd-col">
            <span class="xd-tag">ProcessorInfo：型号、厂商、核心、频率、缓存</span>
            <span class="xd-tag">GpuInfo 列表</span>
            <span class="xd-tag">BoardInfo</span>
          </div>
        </div>
        <div class="xd-group">
          <span class="xd-group-label">每次当场读</span>
          <div class="xd-col">
            <span class="xd-tag">RuntimeInfo：进程、GC、运行时长</span>
            <span class="xd-tag">MemoryInfo</span>
            <span class="xd-tag">DiskInfo 列表</span>
            <span class="xd-tag">NetworkInterfaceInfo 列表</span>
          </div>
        </div>
        <div class="xd-group is-brand">
          <span class="xd-group-label">后台采样的差值</span>
          <div class="xd-col">
            <span class="xd-tag is-brand">ProcessorInfo.UsagePercent</span>
            <span class="xd-tag is-brand">RuntimeInfo.ProcessCpuUsagePercent</span>
            <span class="xd-tag is-brand">Receive / SendBytesPerSecond</span>
            <span class="xd-note">启动后第一个采样间隔内为 null</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
