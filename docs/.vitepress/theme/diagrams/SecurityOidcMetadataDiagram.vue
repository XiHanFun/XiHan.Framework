<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="元数据按需取得并缓存：刷新失败沿用旧密钥，从未取到时 503；令牌的 kid 不认识时按需刷新一次，受最短间隔限制" :min-width="880">
    <div class="xd-col is-center">
      <div class="xd-row">
        <div class="xd-box step">
          <span class="xd-title">读出令牌</span>
          <span class="xd-sub">头部或载荷解析不出：直接拒绝，不访问签发者</span>
        </div>
        <span class="xd-arrow-label">读不出<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-muted outcome">SECURITY_DENIED_003</div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">OpenIdConnectMetadataCache.GetAsync</span>
        <div class="xd-grid" style="--xd-cols: 3">
          <div class="xd-box">
            <span class="xd-title">有缓存且未到刷新时刻</span>
            <span class="xd-sub">直接用；刷新时刻 = 上次成功 + RefreshInterval</span>
          </div>
          <div class="xd-box">
            <span class="xd-title">取发现文档与 JWKS</span>
            <span class="xd-sub">并发只发一次请求；成功即替换缓存</span>
          </div>
          <div class="xd-box is-muted">
            <span class="xd-title">取数失败</span>
            <span class="xd-sub">有旧密钥：沿用并记 Warning，MinimumRefreshInterval 后再试；从未取到：SECURITY_UNAVAILABLE_003（503），5 秒内不再请求</span>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-box step">
          <span class="xd-title">按 JWKS 验签并校验声明</span>
          <span class="xd-sub">签发者始终校验；受众缺省校验；exp 与有效期始终强制</span>
        </div>
        <span class="xd-arrow-label">kid 不认识<span class="xd-arrow is-long" /></span>
        <div class="xd-box outcome">
          <span class="xd-title">RefreshAsync</span>
          <span class="xd-sub">两次按需刷新至少间隔 MinimumRefreshInterval；拿到新的一份才重验</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-box is-brand step">
          <span class="xd-title">Principal(sub, "Bearer")</span>
          <span class="xd-sub">声明按原始类型名进入主体</span>
        </div>
        <span class="xd-tag">或</span>
        <div class="xd-box is-muted outcome">SECURITY_DENIED_003，不区分原因</div>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 400px;
}

.outcome {
  width: 260px;
  font-size: 12px;
}
</style>
