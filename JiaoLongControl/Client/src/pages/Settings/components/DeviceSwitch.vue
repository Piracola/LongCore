<script setup lang="ts">
import { ref, onMounted } from 'vue'
import { Message } from '@arco-design/web-vue'
import SettingCardComponent from '@/components/common/SettingCardComponent.vue'
import type { CommandResult } from '@/utils/bridge'

const props = defineProps<{
  title: string
  description?: string
  read: () => Promise<boolean | null>
  write: (value: boolean) => Promise<CommandResult>
  restartMessage?: string
}>()
const enabled = ref<boolean | null>(null)
const loading = ref(false)

async function readState() {
  try {
    enabled.value = await props.read()
  } catch {
    enabled.value = null
  }
}
async function refresh() {
  if (loading.value) return
  loading.value = true
  await readState()
  loading.value = false
}
onMounted(refresh)

async function change(next: string | boolean | number) {
  if (typeof next !== 'boolean' || loading.value || enabled.value === null) return
  loading.value = true
  const fallback = `未能${next ? '开启' : '关闭'}${props.title}`
  try {
    const result = await props.write(next)
    if (!result.Success) {
      Message.error(result.Message || fallback)
      return
    }
    if (props.restartMessage) {
      enabled.value = next
      Message.warning(props.restartMessage)
      return
    }
    await readState()
    if (enabled.value !== next)
      Message.warning(`已发送请求，未确认${props.title}已${next ? '开启' : '关闭'}`)
  } catch {
    Message.error(fallback)
  } finally {
    loading.value = false
  }
}
</script>

<template>
  <SettingCardComponent
    :title="title"
    :description="enabled === null ? (loading ? '正在读取…' : '未读到当前状态') : description"
  >
    <template #extra>
      <button
        v-if="enabled === null"
        type="button"
        class="btn-ghost"
        :disabled="loading"
        :aria-label="'重新读取' + title"
        @click="refresh"
      >
        重新读取
      </button>
      <a-switch
        v-else
        :aria-label="title"
        :model-value="enabled"
        :loading="loading"
        @change="change"
      >
        <template #checked-icon><icon-check /></template>
        <template #unchecked-icon><icon-close /></template>
      </a-switch>
    </template>
  </SettingCardComponent>
  <slot v-if="enabled" />
</template>
