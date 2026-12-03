<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内存实现的工作单元在已提交的表之上叠一层覆盖层：读己之写，提交时按顺序锁表、先全部校验再一次应用，回滚只是丢弃覆盖层" :min-width="780">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">作用域：InMemoryUnitOfWork</span>
        <div class="xd-col">
          <div class="xd-box is-brand">
            <span class="xd-title">覆盖层</span>
            <span class="xd-sub">新增与更新的副本 · 删除的标识 · 每个标识首次读到的状态（是否存在、并发戳）</span>
          </div>
          <span class="xd-note">查找与查询先看覆盖层，再看已提交的表</span>
        </div>
      </div>
      <div class="xd-col is-center">
        <div class="xd-arrow-label">
          <span>CommitAsync</span>
          <span class="xd-arrow is-brand is-long" />
        </div>
        <div class="xd-arrow-label">
          <span>RollbackAsync：丢弃</span>
          <span class="xd-arrow is-left" />
        </div>
      </div>
      <div class="xd-col">
        <div class="xd-box is-left">
          <span class="xd-title">锁住涉及的表</span>
          <span class="xd-sub">按固定顺序加锁，不会互相等死</span>
        </div>
        <div class="xd-box is-left">
          <span class="xd-title">全部校验</span>
          <span class="xd-sub">新增的标识已被别人提交 → CONFLICT_002；更新或删除的行已被删、戳已变 → CONFLICT_001；表满 → UNAVAILABLE_002</span>
        </div>
        <div class="xd-box is-left is-brand">
          <span class="xd-title">一次应用</span>
          <span class="xd-sub">校验全过才写，任何一项不过整次不写</span>
        </div>
      </div>
      <span class="xd-arrow" />
      <div class="xd-group">
        <span class="xd-group-label">单例：InMemoryStore</span>
        <div class="xd-col">
          <span class="xd-tag">Order 表 ≤ MaxEntitiesPerType</span>
          <span class="xd-tag">Invoice 表 ≤ MaxEntitiesPerType</span>
          <span class="xd-tag">…每种实体一张</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
