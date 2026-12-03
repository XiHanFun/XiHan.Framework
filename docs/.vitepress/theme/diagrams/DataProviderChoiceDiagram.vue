<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三个持久化实现提供同一个能力 persistence.relational@1，操作代码不变；差别在建模方式、多库能力与数据库覆盖面" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>Persistence.InMemory</th>
          <th>Persistence.EntityFrameworkCore</th>
          <th>Persistence.SqlSugar</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>模型从哪来</td>
          <td>不建模</td>
          <td>应用自己的 <code>DbContext</code></td>
          <td>由领域协议约定推出，实体不标 ORM 特性</td>
        </tr>
        <tr>
          <td>表结构管理</td>
          <td>不需要</td>
          <td><span class="xd-good">EF Core 迁移</span>（开发用 <code>EnsureCreated</code>）</td>
          <td>开发用 <code>InitTables</code>，生产走迁移脚本</td>
        </tr>
        <tr>
          <td>命名连接参与业务事务</td>
          <td><span class="xd-bad">不支持</span></td>
          <td><span class="xd-mid">只在绑定它的工作单元里</span></td>
          <td><span class="xd-good">支持</span>，跨连接顺序提交</td>
        </tr>
        <tr>
          <td>租户分库</td>
          <td><span class="xd-bad">不接分片</span></td>
          <td><span class="xd-mid">整个 DbContext 切到分片库</span></td>
          <td><span class="xd-good">按实体落点</span>，平台表仍在默认库</td>
        </tr>
        <tr>
          <td>按时间分表</td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-good">[SplitTable]</span></td>
        </tr>
        <tr>
          <td>读写分离 / 差异日志</td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-bad">无</span></td>
          <td><span class="xd-good">有</span>（Experimental）</td>
        </tr>
        <tr>
          <td>运行时数据源 / 读库结构</td>
          <td><span class="xd-bad">不支持</span></td>
          <td><span class="xd-bad">不支持</span></td>
          <td><span class="xd-good">支持</span></td>
        </tr>
        <tr>
          <td>软删除实体的部分唯一索引</td>
          <td>不建索引</td>
          <td>PostgreSQL、SQLite、SQL Server</td>
          <td>另加 MySQL、Oracle（函数索引）</td>
        </tr>
        <tr>
          <td>Native AOT</td>
          <td><span class="xd-good">兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
          <td><span class="xd-bad">不兼容</span></td>
        </tr>
        <tr>
          <td>适合</td>
          <td>开发、测试、演示</td>
          <td>新项目、团队熟悉 EF Core</td>
          <td>已有 SqlSugar 代码、多库与分表</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
