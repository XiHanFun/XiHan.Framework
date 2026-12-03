<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="软删除实体上的唯一索引只约束未删除的行；不同数据库的建法不同，不支持的组合在启动时失败，不退化成普通唯一索引" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>数据库</th>
          <th>EF Core（ApplyPersistenceConventions）</th>
          <th>SqlSugar（SqlSugarConventions.InitTables）</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>PostgreSQL</td>
          <td><span class="xd-good">HasFilter</span> <code>"IsDeleted" = false</code></td>
          <td><span class="xd-good">带条件的唯一索引</span></td>
        </tr>
        <tr>
          <td>SQLite</td>
          <td><span class="xd-good">HasFilter</span> <code>"IsDeleted" = 0</code></td>
          <td><span class="xd-good">带条件的唯一索引</span></td>
        </tr>
        <tr>
          <td>SQL Server</td>
          <td><span class="xd-good">HasFilter</span> <code>[IsDeleted] = 0</code></td>
          <td><span class="xd-good">筛选索引</span>（键含可空列另加 IS NOT NULL）</td>
        </tr>
        <tr>
          <td>MySQL（8.0.13 起）、Oracle</td>
          <td><span class="xd-bad">建模即失败</span>（写不出函数索引）</td>
          <td><span class="xd-good">函数索引</span> <code>CASE WHEN IsDeleted = 0 THEN 列 END</code></td>
        </tr>
        <tr>
          <td>MariaDB、MySQL 8.0.13 之前</td>
          <td><span class="xd-bad">建模即失败</span></td>
          <td><span class="xd-bad">建索引的语句失败</span>，InitTables 报错</td>
        </tr>
        <tr>
          <td>兼容库与其他数据库（TiDB、OceanBase、达梦、人大金仓、openGauss 等）</td>
          <td>看所用的 EF Core 数据库 Provider：不是 Npgsql、SQLite、SQL Server 的<span class="xd-bad">建模即失败</span></td>
          <td><span class="xd-bad">启动即失败</span>（PERSISTENCE_UNAVAILABLE_008）</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
