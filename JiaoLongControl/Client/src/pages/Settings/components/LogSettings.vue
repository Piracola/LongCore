<script setup lang="ts">
import { computed, onMounted } from 'vue'
import SettingCardComponent from '@/components/common/SettingCardComponent.vue'
import { useConfigStore } from '@/stores/config'
import type { LogLevelName } from '@/types/config'

const configStore = useConfigStore()
onMounted(() => configStore.fetchConfig())

const log = computed(() => configStore.config?.Log)

const levels: Array<{ value: LogLevelName; label: string; hint: string }> = [
  {
    value: 'DEBUG',
    label: '详细',
    hint: '记录所有细节，日志文件最大。排查故障时使用',
  },
  {
    value: 'INFO',
    label: '常规',
    hint: '记录温度调节、保护动作和所有错误',
  },
  { value: 'WARN', label: '精简', hint: '只记录警告和错误' },
  { value: 'ERROR', label: '仅错误', hint: '只记录错误' },
  { value: 'OFF', label: '不记录', hint: '不写日志文件' },
]

const currentLevel = computed<LogLevelName>(() => log.value?.Level ?? 'INFO')
const commandDebug = computed(() => log.value?.CommandDebug ?? false)
const currentHint = computed(() => levels.find((l) => l.value === currentLevel.value)?.hint ?? '')

function pickLevel(value: LogLevelName) {
  if (!configStore.config || currentLevel.value === value) return
  configStore.config.Log.Level = value
  configStore.debouncedSave()
}

function toggleCommandDebug() {
  if (!configStore.config) return
  configStore.config.Log.CommandDebug = !commandDebug.value
  configStore.debouncedSave()
}
</script>

<template>
  <setting-card-component title="日志记录级别" :description="currentHint + '。'">
    <template #extra>
      <div class="seg-group">
        <button
          v-for="opt in levels"
          :key="opt.value"
          class="seg-opt"
          :aria-pressed="currentLevel === opt.value"
          :class="currentLevel === opt.value ? 'seg-selected' : 'text-muted hover:text-ink'"
          @click="pickLevel(opt.value)"
        >
          {{ opt.label }}
        </button>
      </div>
    </template>
  </setting-card-component>

  <setting-card-component
    title="记录硬件读数"
    description="仅在日志级别为「详细」时生效。逐次记录会显著增大日志，排查完请关闭。"
  >
    <template #extra>
      <a-switch
        aria-label="记录硬件读数"
        :model-value="commandDebug"
        @change="toggleCommandDebug"
      ></a-switch>
    </template>
  </setting-card-component>
</template>
