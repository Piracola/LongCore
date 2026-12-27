<script setup lang="ts">
import { computed, onMounted } from 'vue'
import SettingCardComponent from '@/components/common/SettingCardComponent.vue'
import { useConfigStore } from '@/stores/config'
import { applyTheme } from '@/theme/theme'
import type { ThemeMode } from '@/types/config'

const configStore = useConfigStore()
onMounted(() => configStore.fetchConfig())

const options: Array<{ value: ThemeMode; label: string }> = [
  { value: 'light', label: '白色主题' },
  { value: 'dark', label: '深色主题' },
  { value: 'system', label: '跟随系统' },
]

// 配置未加载完成前按默认"跟随系统"展示
const current = computed(() => configStore.config?.App.Theme ?? 'system')

function select(mode: ThemeMode) {
  if (!configStore.config || current.value === mode) return
  configStore.config.App.Theme = mode
  // 即时生效; applyTheme 内部会同步 WPF 窗口底色与 localStorage 防闪烁缓存
  applyTheme(mode)
  configStore.debouncedSave()
}
</script>

<template>
  <setting-card-component title="界面主题">
    <template #extra>
      <div class="seg-group">
        <button
          v-for="opt in options"
          :key="opt.value"
          class="seg-opt"
          :aria-pressed="current === opt.value"
          :class="current === opt.value ? 'seg-selected' : 'text-muted hover:text-ink'"
          @click="select(opt.value)"
        >
          {{ opt.label }}
        </button>
      </div>
    </template>
  </setting-card-component>
</template>
