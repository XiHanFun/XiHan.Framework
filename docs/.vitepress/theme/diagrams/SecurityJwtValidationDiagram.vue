<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

const steps = [
  { title: "签名", sub: "用 Secret 的对称密钥验 HMAC 签名，未签名的令牌直接拒绝", always: true },
  { title: "exp 与有效期", sub: "必须带 exp；nbf / exp 按 ClockSkewSeconds 放宽", always: true },
  { title: "签发者 iss", sub: "配置了 Issuer 才校验", always: false },
  { title: "受众 aud", sub: "配置了 Audience 才校验", always: false },
];
</script>

<template>
  <XdFigure caption="JwtCredentialHandler 的校验：任何一步不过都返回同一个 SECURITY_DENIED_003，不向调用方区分原因" :min-width="820">
    <div class="xd-col is-center">
      <div class="xd-box is-muted step">
        <span class="xd-title">Authorization: Bearer &lt;token&gt;</span>
        <span class="xd-sub">AuthenticationMiddleware 按方案名交给 Bearer 处理器</span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group">
        <span class="xd-group-label">JsonWebTokenHandler.ValidateTokenAsync</span>
        <div class="xd-col">
          <div v-for="step in steps" :key="step.title" class="xd-row">
            <div class="xd-box step" :class="{ 'is-brand': step.always }">
              <span class="xd-title">{{ step.title }}</span>
              <span class="xd-sub">{{ step.sub }}</span>
            </div>
            <span class="xd-tag" :class="{ 'is-brand': step.always }">{{ step.always ? "始终" : "可选" }}</span>
          </div>
        </div>
      </div>
      <div class="xd-row">
        <span class="xd-arrow-label">不通过<span class="xd-arrow is-long" /></span>
        <div class="xd-box is-muted outcome">SECURITY_DENIED_003 · security.token.invalid · 401 Bearer error="invalid_token"</div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-row">
        <div class="xd-box step">
          <span class="xd-title">取 NameClaim（缺省 sub）作主体 ID</span>
          <span class="xd-sub">缺失或空白时同样是 SECURITY_DENIED_003（security.token.subject_missing）</span>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-box is-brand step">
        <span class="xd-title">Principal(sub, "Bearer")</span>
        <span class="xd-sub">全部声明按原始类型名进入主体；显示名取 name；角色取 RoleClaim，租户取 TenantClaim</span>
      </div>
    </div>
  </XdFigure>
</template>

<style scoped>
.step {
  width: 440px;
}

.outcome {
  width: 300px;
  font-size: 12px;
}
</style>
