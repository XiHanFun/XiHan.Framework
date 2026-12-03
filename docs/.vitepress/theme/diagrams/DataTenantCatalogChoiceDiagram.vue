<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两个租户目录的解析、校验与分片语义完全相同，只差租户存在哪里、能不能多实例共享" :min-width="740">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>MultiTenancy.InMemory</th>
          <th>MultiTenancy.Database</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>租户从哪来</td>
          <td>配置 <code>XiHan:MultiTenancy:Tenants</code></td>
          <td>数据库表 <code>TenantRecord</code></td>
        </tr>
        <tr>
          <td>运行时增删（ITenantAdministration）</td>
          <td><span class="xd-mid">可以，重启后回到配置内容</span></td>
          <td><span class="xd-good">可以，随调用的事务持久化</span></td>
        </tr>
        <tr>
          <td>多实例共享同一份目录</td>
          <td><span class="xd-bad">各实例各一份</span></td>
          <td><span class="xd-good">共享</span>；装两级缓存后写入立即传到每个实例</td>
        </tr>
        <tr>
          <td>容量</td>
          <td><code>MaxTenants</code>（1000，含墓碑）</td>
          <td>由数据库决定；查找结果经 <code>ICache</code> 缓存</td>
        </tr>
        <tr>
          <td>额外依赖</td>
          <td><span class="xd-good">无</span></td>
          <td>持久化 Provider、<code>caching.local@1</code></td>
        </tr>
        <tr>
          <td>健康项</td>
          <td><code>multitenancy.inmemory.capacity</code></td>
          <td>无自己的健康项，看持久化与缓存</td>
        </tr>
        <tr>
          <td>Native AOT</td>
          <td><span class="xd-good">兼容</span></td>
          <td><span class="xd-good">兼容</span>（持久化 Provider 另算）</td>
        </tr>
        <tr>
          <td>适合</td>
          <td>租户少、随配置发布；开发与测试</td>
          <td>SaaS：后台开通、停用、改连接</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
