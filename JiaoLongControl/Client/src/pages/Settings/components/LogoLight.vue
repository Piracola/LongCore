<script setup lang="ts">
import { LogoLight, ResultState } from '@/utils/bridge'
import DeviceSwitch from './DeviceSwitch.vue'

async function readLight() {
  const result = await LogoLight.Get()
  if (!result.Success || (result.Data !== ResultState.ON && result.Data !== ResultState.OFF))
    return null
  return result.Data === ResultState.ON
}
</script>

<template>
  <DeviceSwitch
    title="顶盖 Logo 灯"
    :read="readLight"
    :write="(on) => LogoLight.Set(on ? ResultState.ON : ResultState.OFF)"
  />
</template>
