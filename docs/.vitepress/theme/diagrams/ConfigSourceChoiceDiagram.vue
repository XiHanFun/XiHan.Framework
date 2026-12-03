<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="同一个值放在哪里：看它改了以后要不要发版或重启，以及它是不是凭据" :min-width="720">
    <table class="xd-table">
      <thead>
        <tr>
          <th>来源</th>
          <th>改了以后</th>
          <th>适合放</th>
          <th>放凭据</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td><code>appsettings.json</code>、<code>appsettings.{环境}.json</code></td>
          <td>重新构建镜像</td>
          <td>缺省值、按环境区分的缺省</td>
          <td class="xd-bad">不要</td>
        </tr>
        <tr>
          <td>环境变量、命令行参数</td>
          <td>重启进程</td>
          <td>部署时覆盖个别键</td>
          <td class="xd-mid">由平台的 Secret 注入时可以</td>
        </tr>
        <tr>
          <td>挂载目录 <code>XIHAN_CONFIG_PATH</code>（ConfigMap）</td>
          <td>应用选项热更新</td>
          <td>不发版就要调整的整份配置</td>
          <td class="xd-bad">不要</td>
        </tr>
        <tr>
          <td>远程配置 <code>configuration.remote@1</code></td>
          <td>轮询感知后热更新</td>
          <td>多个服务共享、集中管理的配置</td>
          <td class="xd-mid">不建议</td>
        </tr>
        <tr>
          <td>密钥 <code>configuration.secrets@1</code></td>
          <td>按 <code>RefreshInterval</code> 重读</td>
          <td>口令、令牌、连接串</td>
          <td class="xd-good">适合</td>
        </tr>
        <tr>
          <td>资源绑定 <code>XiHan:Bindings</code>、<code>SERVICE_BINDING_ROOT</code></td>
          <td>重启进程</td>
          <td>数据库、缓存、消息代理的地址与凭据</td>
          <td class="xd-good">适合</td>
        </tr>
      </tbody>
    </table>
    <p class="xd-note">框架自己的 <code>XiHan:*</code> 选项在 <code>AddXiHan</code> 时读一次，不论来自哪个来源，改了都要重启才生效</p>
  </XdFigure>
</template>
