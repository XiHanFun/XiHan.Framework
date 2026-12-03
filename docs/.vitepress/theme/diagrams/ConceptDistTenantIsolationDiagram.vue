<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三种隔离模型：越往右隔离越强、每个租户的成本与运维负担越高，常见做法是共享表打底、个别大客户独立库" :min-width="860">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>共享表 + 租户列</th>
          <th>独立 Schema</th>
          <th>独立数据库</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>隔离强度</td>
          <td><span class="xd-mid">逻辑隔离，靠每条查询带租户条件</span></td>
          <td><span class="xd-mid">库内的命名空间隔离</span></td>
          <td><span class="xd-good">物理隔离</span></td>
        </tr>
        <tr>
          <td>每个租户的成本</td>
          <td><span class="xd-good">几乎为零</span></td>
          <td><span class="xd-mid">一套表</span></td>
          <td><span class="xd-bad">一个库或实例</span></td>
        </tr>
        <tr>
          <td>租户数量</td>
          <td><span class="xd-good">上万也可以</span></td>
          <td><span class="xd-mid">数百到数千</span></td>
          <td><span class="xd-bad">受连接数与运维能力限制</span></td>
        </tr>
        <tr>
          <td>表结构升级</td>
          <td><span class="xd-good">一次</span></td>
          <td><span class="xd-mid">每个 Schema 一次</span></td>
          <td><span class="xd-bad">每个库一次，要编排</span></td>
        </tr>
        <tr>
          <td>按租户备份、恢复、迁出</td>
          <td><span class="xd-bad">要按租户列导出</span></td>
          <td><span class="xd-mid">按 Schema</span></td>
          <td><span class="xd-good">整库操作</span></td>
        </tr>
        <tr>
          <td>吵闹的邻居</td>
          <td><span class="xd-bad">大租户拖慢所有人</span></td>
          <td><span class="xd-mid">共用库的资源</span></td>
          <td><span class="xd-good">互不影响</span></td>
        </tr>
        <tr>
          <td>跨租户统计</td>
          <td><span class="xd-good">一条查询</span></td>
          <td><span class="xd-mid">跨 Schema 汇总</span></td>
          <td><span class="xd-bad">逐库汇总</span></td>
        </tr>
        <tr>
          <td>本框架</td>
          <td><span class="xd-good">实体实现 <code>IMultiTenant</code>，仓储自动过滤</span></td>
          <td><span class="xd-mid">不内置；<code>Shard.&lt;key&gt;</code> 属性透传给 Provider 由应用处理</span></td>
          <td><span class="xd-good"><code>multitenancy.sharding@1</code>，租户属性配连接串</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
