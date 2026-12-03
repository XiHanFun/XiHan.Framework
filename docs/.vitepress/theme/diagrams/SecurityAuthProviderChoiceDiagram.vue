<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三种认证 Provider 提供同一个能力 security.authentication@1，区别在令牌由谁签发、密钥怎么管" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>Security.InMemory（ApiKey）</th>
          <th>Security.Jwt</th>
          <th>Security.OpenIdConnect</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>凭据</td>
          <td><code>Authorization: ApiKey &lt;key&gt;</code></td>
          <td><code>Authorization: Bearer &lt;JWT&gt;</code></td>
          <td><code>Authorization: Bearer &lt;JWT&gt;</code></td>
        </tr>
        <tr>
          <td>谁签发</td>
          <td>不签发，key 写在配置里</td>
          <td>应用自己的登录服务</td>
          <td>外部身份提供方</td>
        </tr>
        <tr>
          <td>签名密钥</td>
          <td>无（按 key 比对）</td>
          <td><span class="xd-mid">对称密钥 HS256，签发与校验共用</span></td>
          <td><span class="xd-good">非对称，取自签发者 JWKS，自动轮换</span></td>
        </tr>
        <tr>
          <td>需要出网</td>
          <td>否</td>
          <td>否</td>
          <td><span class="xd-mid">是，取发现文档与 JWKS</span></td>
        </tr>
        <tr>
          <td>Native AOT</td>
          <td><span class="xd-good">兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
        </tr>
        <tr>
          <td>适合</td>
          <td><span class="xd-mid">开发、原型、测试</span></td>
          <td>单体或少量服务、自己管登录</td>
          <td><span class="xd-good">生产、单点登录、多个服务共用身份</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
