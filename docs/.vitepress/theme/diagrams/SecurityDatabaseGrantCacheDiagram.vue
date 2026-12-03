<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="读写分开：单例存储经缓存读、未命中时开只读工作单元查主库，作用域的授予管理在调用的工作单元里写并按主体失效缓存" :min-width="860">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">读：Authorize 阶段的判定</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">PermissionChecker</span>
            <span class="xd-sub">user 与全部 role 一次交给存储</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">DatabasePermissionGrantStore</span>
            <span class="xd-sub">单例 · 结果是冻结集合</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">
            <span class="xd-title">ICache 区 security:grants</span>
            <span class="xd-sub">范围是主体，条目是租户；命中即返回</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">
            <span class="xd-title">未命中的主体：新作用域 + 只读工作单元</span>
            <span class="xd-sub">一次查询，读主库；故障为 SECURITY_UNAVAILABLE_001，不进缓存</span>
          </div>
        </div>
      </div>
      <div class="xd-group xd-fill">
        <span class="xd-group-label">写：处理器里的授予管理</span>
        <div class="xd-col is-center">
          <div class="xd-box">
            <span class="xd-title">IPermissionGrantAdministration</span>
            <span class="xd-sub">作用域服务 PermissionGrantRecordStore</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-brand">
            <span class="xd-title">调用的工作单元</span>
            <span class="xd-sub">一次查已有行，AddRange / RemoveRange；逐项结果</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box">
            <span class="xd-title">InvalidateAsync(涉及的主体)</span>
            <span class="xd-sub">写入后一次，作用域释放时再一次；按主体换代数</span>
          </div>
          <span class="xd-arrow is-down" />
          <div class="xd-box is-muted">
            <span class="xd-title">所有共用缓存的实例</span>
            <span class="xd-sub">Caching.Hybrid + Redis 立即失效；否则靠存活时间收敛</span>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
