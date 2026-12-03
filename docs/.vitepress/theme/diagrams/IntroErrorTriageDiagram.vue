<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="排查从错误码开始：DOMAIN 段指出是哪个子系统，KIND 段决定 HTTP 状态码与命令行退出码；先分清是启动期失败还是调用期失败，再到对应章节找原因" :min-width="800">
    <div class="xd-col">
      <div class="xd-row">
        <div class="xd-box is-brand"><span class="xd-title"><code>DOMAIN_KIND_NNN</code></span><span class="xd-sub">如 SECURITY_DENIED_004</span></div>
      </div>
      <div class="xd-row is-top">
        <div class="xd-col xd-fill">
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left"><span class="xd-title">DOMAIN：哪个子系统</span><span class="xd-sub">KERNEL · SECURITY · PERSISTENCE · CACHING · PROTOCOLS · PLUGINS …</span></div>
        </div>
        <div class="xd-col xd-fill">
          <span class="xd-arrow is-down" />
          <div class="xd-box is-left"><span class="xd-title">KIND：什么性质</span><span class="xd-sub">VALIDATION 400 · DENIED 403/401 · NOTFOUND 404 · CONFLICT 409 · UNAVAILABLE 503/429 · TIMEOUT 504</span></div>
        </div>
      </div>
      <div class="xd-row is-top">
        <div class="xd-group xd-fill">
          <span class="xd-group-label">启动期失败：应用不启动</span>
          <div class="xd-col">
            <div class="xd-box is-muted"><span class="xd-sub">KERNEL_CAPABILITY_*：能力图谱求解不了</span></div>
            <div class="xd-box is-muted"><span class="xd-sub">KERNEL_VALIDATION_005/006、SECURITY_VALIDATION_004：权限与授权配不齐</span></div>
            <div class="xd-box is-muted"><span class="xd-sub">XHG*：编译期就被生成器拦下</span></div>
          </div>
        </div>
        <div class="xd-group xd-fill">
          <span class="xd-group-label">调用期失败：Problem Details 或退出码</span>
          <div class="xd-col">
            <div class="xd-box is-muted"><span class="xd-sub">KERNEL_UNAVAILABLE_*：未就绪、限流、并发上限、熔断</span></div>
            <div class="xd-box is-muted"><span class="xd-sub">SECURITY_DENIED_*：未认证、缺权限、需要二次验证</span></div>
            <div class="xd-box is-muted"><span class="xd-sub">PERSISTENCE_*：没有工作单元、缺租户</span></div>
          </div>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
