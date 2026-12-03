<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="内存本地化只读嵌入的目录，译文随版本发布；数据库本地化在它前面叠一层可在线修改的翻译，代价是依赖关系型持久化与缓存" :min-width="720">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>Localization.InMemory</th>
          <th>Localization.Database</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>角色</td>
          <td>默认实现，各档 Profile 已装配</td>
          <td>显式 Provider，装上即顶替内存本地化</td>
        </tr>
        <tr>
          <td>译文来源</td>
          <td>嵌入程序集的 <code>Localization/&lt;区域&gt;.json</code></td>
          <td>数据库翻译优先，没有的再查嵌入目录</td>
        </tr>
        <tr>
          <td>改译文</td>
          <td><span class="xd-mid">改文件、重新发布</span></td>
          <td><span class="xd-good">运行期写表</span>，所有实例在核对间隔内生效</td>
        </tr>
        <tr>
          <td>依赖</td>
          <td><span class="xd-good">无外部基础设施</span></td>
          <td>关系型持久化、本地缓存；多实例要两级缓存</td>
        </tr>
        <tr>
          <td>启动</td>
          <td>注册即可用</td>
          <td>进入服务状态后首次加载，此前只有嵌入目录</td>
        </tr>
        <tr>
          <td>容量</td>
          <td>与嵌入文件相同</td>
          <td>进程内快照，最多 <code>MaxTranslations</code> 条</td>
        </tr>
        <tr>
          <td>适合</td>
          <td>译文由开发维护、随代码评审</td>
          <td>运营或客户自己改措辞、按租户定制术语</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
