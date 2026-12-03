<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三种发布方式的取舍：默认的框架依赖发布最省事，Native AOT 换来启动与内存优势，代价是不能用运行期生成代码的库" :min-width="680">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th>框架依赖（JIT）</th>
          <th>自包含（JIT）</th>
          <th>Native AOT</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>目标机器要装 .NET 运行时</td>
          <td class="xd-mid">要</td>
          <td class="xd-good">不要</td>
          <td class="xd-good">不要</td>
        </tr>
        <tr>
          <td>冷启动与内存占用</td>
          <td class="xd-mid">一般</td>
          <td class="xd-mid">一般</td>
          <td class="xd-good">快、低</td>
        </tr>
        <tr>
          <td>发布体积</td>
          <td class="xd-good">最小</td>
          <td class="xd-bad">大</td>
          <td class="xd-mid">中等，可裁剪</td>
        </tr>
        <tr>
          <td>反射、动态代码与运行期生成代码</td>
          <td class="xd-good">都能用</td>
          <td class="xd-good">都能用</td>
          <td class="xd-bad">受限，依赖须兼容 AOT</td>
        </tr>
        <tr>
          <td>长时间运行后的峰值吞吐</td>
          <td class="xd-good">JIT 按运行情况优化</td>
          <td class="xd-good">同左</td>
          <td class="xd-mid">编译期定型</td>
        </tr>
        <tr>
          <td>构建耗时与平台</td>
          <td class="xd-good">快，跨平台</td>
          <td class="xd-mid">按目标平台各发一份</td>
          <td class="xd-bad">慢，按目标平台、要本机工具链</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
