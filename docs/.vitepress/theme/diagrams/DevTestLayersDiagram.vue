<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="测试按层组织：越往下越快、越多，越往上越接近真实部署；每层只测这一层才看得到的行为" :min-width="820">
    <table class="xd-table">
      <thead>
        <tr>
          <th>层</th>
          <th>测什么</th>
          <th>用什么</th>
          <th>速度</th>
          <th>外部服务</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>端到端 HTTP</td>
          <td>路由、状态码、Problem Details 的形状</td>
          <td><code>WebApplicationFactory</code></td>
          <td><span class="xd-bad">慢</span></td>
          <td><span class="xd-mid">按需</span></td>
        </tr>
        <tr>
          <td>一致性</td>
          <td>自己的 Provider 与默认实现语义一致</td>
          <td><code>&lt;领域&gt;.Conformance</code> 套件</td>
          <td><span class="xd-mid">中</span></td>
          <td><span class="xd-mid">有环境变量才跑</span></td>
        </tr>
        <tr>
          <td>子系统组合</td>
          <td>特性与 Profile 装配在一起后的行为：权限、事务、事件</td>
          <td><code>TestHost</code> + <code>UseStandardProfile()</code></td>
          <td><span class="xd-good">快</span></td>
          <td><span class="xd-good">不需要</span></td>
        </tr>
        <tr>
          <td>管道集成</td>
          <td>中间件、操作经完整管道的结果</td>
          <td><code>TestHost</code> + <code>StubFeature</code></td>
          <td><span class="xd-good">快</span></td>
          <td><span class="xd-good">不需要</span></td>
        </tr>
        <tr>
          <td>单元</td>
          <td><code>HandleAsync</code>、中间件、管道外的服务逻辑</td>
          <td><code>TestInvocationContext</code>、<code>Scripted*</code>、<code>FaultyCache</code></td>
          <td><span class="xd-good">最快</span></td>
          <td><span class="xd-good">不需要</span></td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
