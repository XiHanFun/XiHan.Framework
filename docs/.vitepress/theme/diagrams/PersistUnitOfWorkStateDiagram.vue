<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="工作单元的状态只能向前走一次；HasTransaction 是 Active 期间的另一条轴，第一次写入前为假" :min-width="760">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box state">
          <span class="xd-title">NotStarted</span>
          <span class="xd-sub">仓储不可用</span>
        </div>
        <div class="xd-arrow-label">
          <span>BeginAsync</span>
          <span class="xd-arrow is-brand" />
        </div>
        <div class="xd-group is-brand xd-fill">
          <span class="xd-group-label">Active</span>
          <div class="xd-row">
            <div class="xd-box xd-fill">
              <span class="xd-title">HasTransaction = false</span>
              <span class="xd-sub">只读过数据，不占数据库事务</span>
            </div>
            <div class="xd-arrow-label">
              <span>首次写入</span>
              <span class="xd-arrow" />
            </div>
            <div class="xd-box xd-fill">
              <span class="xd-title">HasTransaction = true</span>
              <span class="xd-sub">写入都在这个事务里</span>
            </div>
          </div>
        </div>
        <div class="xd-col">
          <div class="xd-arrow-label">
            <span>CommitAsync</span>
            <span class="xd-arrow" />
          </div>
          <div class="xd-arrow-label">
            <span>RollbackAsync</span>
            <span class="xd-arrow" />
          </div>
        </div>
        <div class="xd-col">
          <div class="xd-box state">
            <span class="xd-title">Committed</span>
          </div>
          <div class="xd-box state is-muted">
            <span class="xd-title">RolledBack</span>
          </div>
        </div>
      </div>
      <div class="xd-row is-top">
        <div class="xd-box is-left is-muted xd-fill">
          <span class="xd-sub">只读工作单元（<code>IsReadOnly = true</code>）从不开事务：仓储写入返回 <code>PERSISTENCE_UNEXPECTED_001</code>，此后提交只回滚</span>
        </div>
        <div class="xd-box is-left is-muted xd-fill">
          <span class="xd-sub">违反顺序（重复开始、未开始就提交）抛出携带 <code>PERSISTENCE_VALIDATION_002</code> 的 <code>FrameworkException</code></span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.state {
  min-width: 110px;
}
</style>
