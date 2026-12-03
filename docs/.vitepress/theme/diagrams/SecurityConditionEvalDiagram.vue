<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="条件集由组构成，组内的子句为且、组间为或；子句取不到属性按无法判定计，任一组命中整个条件集即命中" :min-width="760">
    <div class="xd-col">
      <div class="xd-row is-top">
        <div class="xd-box is-muted">
          <span class="xd-title">ConditionClause</span>
          <span class="xd-sub">属性名 · 运算符 · 条件值原文 · 取反</span>
        </div>
        <span class="xd-arrow-label">Compile<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-muted">
          <span class="xd-title">CompiledConditionSet</span>
          <span class="xd-sub">Errors 非空就在保存前拒绝</span>
        </div>
        <span class="xd-arrow-label">EvaluateAsync<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-brand">
          <span class="xd-title">ConditionEvaluationResult</span>
          <span class="xd-sub">Outcome · IsMatched</span>
        </div>
      </div>
      <div class="xd-group is-brand">
        <span class="xd-group-label">ConditionSet：任一组命中即命中（或）</span>
        <div class="xd-row is-top">
          <div class="xd-group xd-fill">
            <span class="xd-group-label">组 1：全部子句命中（且）</span>
            <div class="xd-col">
              <div class="xd-box is-left"><code>subject.roleCodes Contains auditor</code> <span class="xd-tag">NotMatched</span></div>
            </div>
          </div>
          <div class="xd-group xd-fill">
            <span class="xd-group-label">组 2：全部子句命中（且）</span>
            <div class="xd-col">
              <div class="xd-box is-left"><code>subject.roleCodes Contains staff</code> <span class="xd-tag is-brand">Matched</span></div>
              <div class="xd-box is-left"><code>environment.time Between 09:00,18:00</code> <span class="xd-tag is-brand">Matched</span></div>
            </div>
          </div>
        </div>
      </div>
      <div class="xd-grid" style="--xd-cols: 4">
        <div class="xd-box"><span class="xd-title">Matched</span><span class="xd-sub">判定成立</span></div>
        <div class="xd-box"><span class="xd-title">NotMatched</span><span class="xd-sub">判定不成立</span></div>
        <div class="xd-box"><span class="xd-title">Indeterminate</span><span class="xd-sub">取不到或种类不符，按不命中计</span></div>
        <div class="xd-box"><span class="xd-title">Pending</span><span class="xd-sub">属性暂不可得，由应用决定</span></div>
      </div>
    </div>
  </XdFigure>
</template>
