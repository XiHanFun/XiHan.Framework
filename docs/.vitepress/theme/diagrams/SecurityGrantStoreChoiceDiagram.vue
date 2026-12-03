<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两种授予存储提供同一个能力 security.authorization@1，检查器、策略与 Authorize 阶段完全相同，区别只在授予放在哪里" :min-width="720">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>Security.InMemory</th>
          <th>Security.Database</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>授予从哪来</td>
          <td>启动时读配置，运行时可经授予管理增删</td>
          <td>数据库表 <code>PermissionGrantRecord</code></td>
        </tr>
        <tr>
          <td>重启之后</td>
          <td><span class="xd-bad">运行时的增删丢失</span>，恢复为配置内容</td>
          <td><span class="xd-good">保留</span></td>
        </tr>
        <tr>
          <td>容量</td>
          <td><span class="xd-mid">MaxGrants，缺省 10000 条</span></td>
          <td><span class="xd-good">不限条数</span>，缓存容量由缓存 Provider 管</td>
        </tr>
        <tr>
          <td>多实例</td>
          <td><span class="xd-bad">各实例各一份</span></td>
          <td><span class="xd-good">共享</span>，写入后经缓存失效传到其他实例</td>
        </tr>
        <tr>
          <td>额外依赖</td>
          <td>无</td>
          <td><code>persistence.relational@1</code>、<code>caching.local@1</code></td>
        </tr>
        <tr>
          <td>提供认证</td>
          <td>是（ApiKey）</td>
          <td>否</td>
        </tr>
        <tr>
          <td>适合</td>
          <td>开发、测试、授予随配置提交的小工具</td>
          <td>授予由管理后台维护的生产应用</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
