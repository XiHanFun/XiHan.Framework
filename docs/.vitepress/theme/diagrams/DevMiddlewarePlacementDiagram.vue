<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="中间件挂在某个阶段；阶段内先按位置、归属的清单 ID、登记顺序排出基准次序，再按 Before / After 约束调整，约束不能跨阶段" :min-width="860">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-muted">… Authorize</div>
        <span class="xd-arrow" />
        <div class="xd-group is-brand xd-fill">
          <span class="xd-group-label">Validate 阶段</span>
          <div class="xd-row">
            <div class="xd-col is-center">
              <span class="xd-note">Placement.Beginning</span>
              <div class="xd-box">
                <span class="xd-title">A</span>
                <span class="xd-sub">清单 xihan.contoso.audit</span>
              </div>
            </div>
            <span class="xd-arrow" />
            <div class="xd-col is-center">
              <span class="xd-note">Placement.End（缺省）</span>
              <div class="xd-row">
                <div class="xd-box">
                  <span class="xd-title">B</span>
                  <span class="xd-sub">清单 xihan.contoso.billing</span>
                </div>
                <span class="xd-arrow" />
                <div class="xd-box is-brand">
                  <span class="xd-title">RequireCorrelation</span>
                  <span class="xd-sub">清单 xihan.contoso.notes</span>
                  <span class="xd-sub">Before&lt;RequireCorrelation, B&gt;() 挪到 B 之前</span>
                </div>
              </div>
            </div>
          </div>
        </div>
        <span class="xd-arrow" />
        <div class="xd-box is-muted">Idempotency …</div>
      </div>
      <div class="xd-row">
        <span class="xd-tag">约束成环：KERNEL_PIPELINE_001</span>
        <span class="xd-tag">跨阶段约束：KERNEL_PIPELINE_003</span>
        <span class="xd-tag">不调用 nextStep 即短路，SetOutcome 写失败结果</span>
      </div>
    </div>
  </XdFigure>
</template>
