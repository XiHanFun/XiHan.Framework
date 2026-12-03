<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个应用里可以混用：大多数租户共库，大客户各自一库，中等租户几家合用一个分片库；行级过滤在每种布局里都照常生效" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>布局</th>
          <th>怎样配置</th>
          <th>隔离强度</th>
          <th>成本与运维</th>
          <th>适合</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>共库（行级）</td>
          <td>租户不配 <code>ConnectionString</code></td>
          <td><span class="xd-mid">靠 TenantId 过滤</span></td>
          <td><span class="xd-good">一套库、一次迁移</span></td>
          <td>中小租户、数量多</td>
        </tr>
        <tr>
          <td>独立库（库级）</td>
          <td>每个租户一条自己的 <code>ConnectionString</code></td>
          <td><span class="xd-good">物理分开</span></td>
          <td><span class="xd-bad">库数随租户增长，迁移逐库执行</span></td>
          <td>大客户、合规、独立备份</td>
        </tr>
        <tr>
          <td>分组分库</td>
          <td>几个租户写同一条 <code>ConnectionString</code></td>
          <td><span class="xd-mid">组内靠 TenantId 过滤</span></td>
          <td><span class="xd-mid">库数可控，按组扩容</span></td>
          <td>租户数量大、需要水平扩展</td>
        </tr>
        <tr>
          <td>Schema 级</td>
          <td><code>Shard.&lt;key&gt;</code> 透传，应用在配置回调里处理</td>
          <td><span class="xd-mid">取决于应用</span></td>
          <td><span class="xd-mid">框架不内建</span></td>
          <td>已有按 Schema 隔离的库</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
