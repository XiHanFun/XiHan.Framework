<script setup lang="ts">
import XdFigure from "../components/XdFigure.vue";
</script>

<template>
  <XdFigure caption="三种隔离级别的取舍：越往右边界越硬、能接进宿主的越多，代价是调用开销或语言与 ABI 的约束" :min-width="820">
    <table class="xd-table">
      <thead>
        <tr>
          <th>维度</th>
          <th><code>in-process</code><br />Plugins.InProcess</th>
          <th><code>out-of-process</code><br />Plugins.OutOfProcess</th>
          <th><code>wasm</code><br />Plugins.Wasm</th>
        </tr>
      </thead>
      <tbody>
        <tr>
          <td>载体</td>
          <td>可收集的 AssemblyLoadContext</td>
          <td>子进程 + 本机 gRPC（<code>xihan.plugin.v1</code>）</td>
          <td>宿主进程内的 wasmtime 沙箱</td>
        </tr>
        <tr>
          <td>信任边界</td>
          <td><span class="xd-bad">无，同进程可访问一切</span></td>
          <td><span class="xd-mid">进程边界，权限等同系统账户</span></td>
          <td><span class="xd-good">沙箱：内存、栈、CPU 有上限，无网络</span></td>
        </tr>
        <tr>
          <td>实现语言</td>
          <td><span class="xd-mid">.NET</span></td>
          <td><span class="xd-good">任意（有 gRPC 与 protobuf 即可）</span></td>
          <td><span class="xd-mid">能编译成 WASI preview 1 reactor 的语言</span></td>
        </tr>
        <tr>
          <td>能接进宿主的</td>
          <td><span class="xd-bad">只有插件自己容器里的服务</span></td>
          <td><span class="xd-mid">操作、事件处理器</span></td>
          <td><span class="xd-good">操作、事件处理器、管道中间件</span></td>
        </tr>
        <tr>
          <td>崩溃的影响</td>
          <td><span class="xd-bad">可能拖垮宿主进程</span></td>
          <td><span class="xd-good">只有插件进程，宿主按退避重启</span></td>
          <td><span class="xd-good">陷阱只毁实例，宿主按退避重建</span></td>
        </tr>
        <tr>
          <td>调用开销</td>
          <td><span class="xd-good">方法调用</span></td>
          <td><span class="xd-bad">跨进程 RPC</span></td>
          <td><span class="xd-mid">进程内复制 JSON，单实例串行</span></td>
        </tr>
        <tr>
          <td>稳定性</td>
          <td>Preview</td>
          <td>Preview</td>
          <td>Experimental</td>
        </tr>
        <tr>
          <td>适合</td>
          <td>受信任的 .NET 扩展</td>
          <td>第三方或多语言扩展、远程 Provider</td>
          <td>不可信代码、管道里的轻量判定</td>
        </tr>
      </tbody>
    </table>
  </XdFigure>
</template>
