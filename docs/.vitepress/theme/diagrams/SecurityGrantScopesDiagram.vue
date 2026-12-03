<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="授予的三种范围：平台授予只在不带租户的调用里生效，每个租户的授予与租户专属授予只在带租户的调用里生效" :min-width="700">
    <table class="xd-table">
      <thead>
        <tr>
          <th>授予的 TenantId</th>
          <th>含义</th>
          <th>平台调用（无租户）</th>
          <th>租户 acme 的调用</th>
          <th>租户 globex 的调用</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td><code>null</code></td>
          <td>平台授予</td>
          <td><span class="xd-good">生效</span></td>
          <td><span class="xd-bad">不生效</span></td>
          <td><span class="xd-bad">不生效</span></td>
        </tr>
        <tr>
          <td><code>*</code>（<code>PermissionGrant.AnyTenant</code>）</td>
          <td>每个租户的授予</td>
          <td><span class="xd-bad">不生效</span></td>
          <td><span class="xd-good">生效</span></td>
          <td><span class="xd-good">生效</span></td>
        </tr>
        <tr>
          <td><code>acme</code></td>
          <td>租户专属授予</td>
          <td><span class="xd-bad">不生效</span></td>
          <td><span class="xd-good">生效</span></td>
          <td><span class="xd-bad">不生效</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
