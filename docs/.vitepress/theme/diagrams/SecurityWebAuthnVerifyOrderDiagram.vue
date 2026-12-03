<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";

type Check = { what: string; reasons: string };

const registration: Check[] = [
  { what: "凭据类型、id 与 rawId", reasons: "id" },
  { what: "解析客户端数据", reasons: "client_data" },
  { what: "仪式类型、挑战、来源、跨源", reasons: "type · challenge · origin · cross_origin" },
  { what: "解析证明对象与认证器数据", reasons: "attestation_object · authenticator_data" },
  { what: "RP ID 哈希、用户在场、用户验证、备份标志", reasons: "rp_id · user_present · user_verified · flags" },
  { what: "证明凭据数据与凭据 ID", reasons: "attested_credential · credential_id" },
  { what: "COSE 公钥与算法", reasons: "public_key · SECURITY_VALIDATION_007" },
  { what: "none 证明的声明为空", reasons: "attestation" },
];

const authentication: Check[] = [
  { what: "凭据类型、id 与 rawId", reasons: "id" },
  { what: "响应的凭据就是存储的那个", reasons: "credential" },
  { what: "解析并核对客户端数据", reasons: "client_data · type · challenge · origin · cross_origin" },
  { what: "解析并核对认证器数据", reasons: "authenticator_data · rp_id · user_present · user_verified · flags" },
  { what: "存储的公钥", reasons: "public_key · SECURITY_VALIDATION_007" },
  { what: "签名（覆盖认证器数据与客户端数据哈希）", reasons: "signature" },
  { what: "凭据属于谁", reasons: "user_handle" },
  { what: "签名计数增加", reasons: "SECURITY_DENIED_006" },
];
</script>

<template>
  <XdFigure caption="核对按固定顺序进行，第一处不符即返回带 reason 的失败；凭据属于谁与签名计数都放在验签之后，没有私钥的人试探不出它们" :min-width="900">
    <div class="xd-row is-top">
      <div class="xd-group xd-fill">
        <span class="xd-group-label">VerifyRegistration</span>
        <div class="xd-col">
          <template v-for="(check, index) in registration" :key="check.what">
            <div class="xd-box is-left">
              <span class="xd-title">{{ index + 1 }}. {{ check.what }}</span>
              <span class="xd-sub"><code>{{ check.reasons }}</code></span>
            </div>
          </template>
        </div>
      </div>
      <div class="xd-group is-brand xd-fill">
        <span class="xd-group-label">VerifyAuthentication</span>
        <div class="xd-col">
          <template v-for="(check, index) in authentication" :key="check.what">
            <div class="xd-box is-left" :class="{ 'is-brand': index >= 5 }">
              <span class="xd-title">{{ index + 1 }}. {{ check.what }}</span>
              <span class="xd-sub"><code>{{ check.reasons }}</code></span>
            </div>
          </template>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
