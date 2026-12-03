<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="两种模块系统在每个环节上的取舍：扫描少写代码，清单把装配关系写成可校验、可打印的数据" :min-width="760">
    <table class="xd-table">
      <thead>
        <tr>
          <th>环节</th>
          <th>按程序集扫描的模块系统</th>
          <th>清单驱动的显式装配（本框架）</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>模块怎样进入应用</td>
          <td>引用程序集后，启动时扫描发现模块类</td>
          <td><span class="xd-good">显式</span>：<code>UseFeature&lt;T&gt;()</code> 逐个写出</td>
        </tr>
        <tr>
          <td>依赖怎样声明</td>
          <td><span class="xd-mid">按类型</span>：标注依赖的模块类，编译期绑定到具体模块</td>
          <td><span class="xd-good">按能力</span>：清单写能力 ID 与接口版本，不绑定提供者</td>
        </tr>
        <tr>
          <td>服务怎样注册</td>
          <td><span class="xd-good">省代码</span>：实现约定接口或加标注即自动注册</td>
          <td><span class="xd-mid">多写几行</span>：<code>Configure</code> 里一行一个，生成器代劳的也要显式调用</td>
        </tr>
        <tr>
          <td>缺东西何时暴露</td>
          <td><span class="xd-mid">偏晚</span>：漏注册的服务多在第一次解析时才失败</td>
          <td><span class="xd-good">启动前</span>：能力缺失、成环、多个候选在构建期报错</td>
        </tr>
        <tr>
          <td>换一个实现</td>
          <td><span class="xd-mid">靠注册顺序</span>：后注册覆盖先注册</td>
          <td><span class="xd-good">靠选择</span>：加入 Provider，默认实现让位，结果可打印</td>
        </tr>
        <tr>
          <td>Native AOT 与裁剪</td>
          <td><span class="xd-bad">要额外处理</span>：扫描依赖反射</td>
          <td><span class="xd-good">友好</span>：内核零反射，登记代码在编译期生成</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
