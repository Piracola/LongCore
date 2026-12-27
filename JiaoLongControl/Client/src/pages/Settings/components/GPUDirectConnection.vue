<script setup lang="ts">
import { GPU, GPUMode } from '@/utils/bridge'
import DeviceSwitch from './DeviceSwitch.vue'

async function readMode() {
  const result = await GPU.Get()
  if (
    !result.Success ||
    (result.Data !== GPUMode.DiscreteMode && result.Data !== GPUMode.HybridMode)
  )
    return null
  return result.Data === GPUMode.DiscreteMode
}
</script>

<template>
  <DeviceSwitch
    title="独显直连"
    description="关闭后使用混合输出。开关显示请求的模式，重启电脑后生效。"
    :read="readMode"
    :write="(on) => GPU.Set(on ? GPUMode.DiscreteMode : GPUMode.HybridMode)"
    restart-message="已发送切换请求，重启电脑后生效"
  />
</template>
