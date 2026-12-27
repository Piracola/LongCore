<script setup lang="ts">
import { ref } from 'vue'
import { Message } from '@arco-design/web-vue'
import SettingCardComponent from '@/components/common/SettingCardComponent.vue'
import { SystemInfo } from '@/utils/bridge'

const PAWNIO_URL = 'https://pawnio.eu/'
const loading = ref(false)

async function openWebsite() {
  loading.value = true
  try {
    const res = await SystemInfo.OpenUrl(PAWNIO_URL)
    if (res.Success) {
      Message.success('已打开 PawnIO 官网')
    } else {
      Message.error(res.Message || '未能打开 PawnIO 官网')
    }
  } catch (e) {
    Message.error('未能打开 PawnIO 官网')
    console.error(e)
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <setting-card-component
    title="PawnIO 驱动"
    description="Ryzen SMU 需要此驱动。安装后请重启 LongCore。"
  >
    <template #extra>
      <a-button type="primary" :loading="loading" @click="openWebsite"> 打开 PawnIO 官网 </a-button>
    </template>
  </setting-card-component>
</template>

<style scoped></style>
