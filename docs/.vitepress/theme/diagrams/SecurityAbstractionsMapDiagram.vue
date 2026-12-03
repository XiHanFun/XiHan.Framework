<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内核给出主体、安全上下文与策略接口，本包在其上定义认证、授权、授予与条件的组件，Provider 按能力 ID 提供实现" :min-width="820">
    <div class="xd-col">
      <div class="xd-layer">
        <span class="xd-layer-name">内核原语</span>
        <span class="xd-layer-body"><code>Principal</code> · <code>SecurityContext</code> · <code>AuthorizationRequest</code> / <code>AuthorizationDecision</code> · <code>IPolicy</code> · <code>PermissionRegistry</code> · <code>ResourceName</code></span>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-group is-brand">
        <span class="xd-group-label">Security.Abstractions</span>
        <div class="xd-grid" style="--xd-cols: 3">
          <div class="xd-box is-left">
            <span class="xd-title">认证</span>
            <span class="xd-sub"><code>ICredentialHandler</code> · <code>AuthenticationCredential</code> · <code>AuthenticationMiddleware</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">授权</span>
            <span class="xd-sub"><code>AuthorizationRequirement</code> · <code>PolicyCatalog</code> · <code>PermissionPolicy</code> · <code>StepUpAuthentication</code> · <code>AuthorizationMiddleware</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">授予</span>
            <span class="xd-sub"><code>IPermissionGrantStore</code> · <code>IPermissionChecker</code> · <code>IPermissionFilter</code> · <code>IPermissionGrantSource</code> · <code>IPermissionGrantAdministration</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">条件引擎</span>
            <span class="xd-sub"><code>ConditionSet</code> · <code>IConditionCompiler</code> · <code>IConditionEvaluator</code> · <code>IConditionAttributeSource</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">IP 归属地</span>
            <span class="xd-sub"><code>IIpRegionResolver</code> · <code>IpRegion</code></span>
          </div>
          <div class="xd-box is-left">
            <span class="xd-title">常量</span>
            <span class="xd-sub"><code>SecurityCapabilities</code> · <code>SecurityErrors</code> · <code>SecurityMessages</code> · <code>SecurityOptions</code></span>
          </div>
        </div>
      </div>
      <span class="xd-arrow is-down" />
      <div class="xd-grid" style="--xd-cols: 4">
        <div class="xd-box">
          <span class="xd-title">security.authentication@1</span>
          <span class="xd-sub">InMemory（ApiKey）· Jwt · OpenIdConnect</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">security.authorization@1</span>
          <span class="xd-sub">InMemory · Database</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">security.ip-region@1</span>
          <span class="xd-sub">Ip2Region</span>
        </div>
        <div class="xd-box">
          <span class="xd-title">security.webauthn@1</span>
          <span class="xd-sub">WebAuthn</span>
        </div>
      </div>
    </div>
  </XdFigure>
</template>
