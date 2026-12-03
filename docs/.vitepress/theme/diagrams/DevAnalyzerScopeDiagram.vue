<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="规则按项目的 MSBuild 属性生效：引用分析器即得到 XH0003，XiHanFrameworkPackage 打开框架包规则，XiHanRing 为 0 或 1 才查反射" :min-width="820">
    <table class="xd-table">
      <thead>
        <tr>
          <th>规则</th>
          <th>只引用分析器（应用）</th>
          <th><code>XiHanFrameworkPackage=true</code></th>
          <th><code>XiHanRing=0</code> 或 <code>1</code></th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>XH0003 不用别人的 Internal API</td>
          <td><span class="xd-good">生效</span></td>
          <td><span class="xd-good">生效</span></td>
          <td><span class="xd-good">生效</span></td>
        </tr>
        <tr>
          <td>XH0001 / XH0002 / XH0004 公开类型的标注与命名</td>
          <td><span class="xd-mid">不查</span></td>
          <td><span class="xd-good">生效</span></td>
          <td><span class="xd-mid">随 XiHanFrameworkPackage</span></td>
        </tr>
        <tr>
          <td>XH0006 / XH0007 稳定性级别的依赖与嵌套</td>
          <td><span class="xd-mid">不查</span></td>
          <td><span class="xd-good">生效</span></td>
          <td><span class="xd-mid">随 XiHanFrameworkPackage</span></td>
        </tr>
        <tr>
          <td>XH0008 Stable 不用可选参数</td>
          <td><span class="xd-mid">不查</span></td>
          <td><span class="xd-good">生效</span>，程序集名以 <code>.Testing</code> / <code>.Conformance</code> 结尾的除外</td>
          <td><span class="xd-mid">随 XiHanFrameworkPackage</span></td>
        </tr>
        <tr>
          <td>XH0005 零反射</td>
          <td><span class="xd-mid">不查</span></td>
          <td><span class="xd-mid">不查</span></td>
          <td><span class="xd-good">生效</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
