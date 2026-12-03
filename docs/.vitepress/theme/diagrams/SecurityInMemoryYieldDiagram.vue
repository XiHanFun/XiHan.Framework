<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="清单角色是 default：显式装配的 Provider 胜出时，Security.InMemory 只让出被顶替的那项能力，两项都被顶替时不装配" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>装配的安全特性</th>
          <th>认证 security.authentication@1</th>
          <th>授权 security.authorization@1</th>
          <th>InMemory 登记什么</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>只有 Standard 组合包</td>
          <td><span class="xd-good">InMemory（ApiKey）</span></td>
          <td><span class="xd-good">InMemory</span></td>
          <td>主体存储、ApiKey 处理器、授予存储、检查器、策略目录与两个阶段的中间件</td>
        </tr>
        <tr>
          <td>+ <code>Security.Jwt</code> 或 <code>Security.OpenIdConnect</code></td>
          <td><span class="xd-mid">Jwt / OpenIdConnect</span></td>
          <td><span class="xd-good">InMemory</span></td>
          <td>只有授权部分</td>
        </tr>
        <tr>
          <td>+ <code>Security.Database</code></td>
          <td><span class="xd-good">InMemory（ApiKey）</span></td>
          <td><span class="xd-mid">Database</span></td>
          <td>只有认证部分</td>
        </tr>
        <tr>
          <td>+ <code>Security.Jwt</code> + <code>Security.Database</code></td>
          <td><span class="xd-mid">Jwt</span></td>
          <td><span class="xd-mid">Database</span></td>
          <td><span class="xd-bad">不装配</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
