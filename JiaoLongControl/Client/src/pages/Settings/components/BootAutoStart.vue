<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { Message } from '@arco-design/web-vue'
import SettingCardComponent from '@/components/common/SettingCardComponent.vue'
import DeviceSwitch from './DeviceSwitch.vue'
import { Boot } from '@/utils/bridge'
import { useConfigStore } from '@/stores/config'

const configStore = useConfigStore()

// 自启时最小化 = App.BootMinimized 配置, 仅当自启开启时显示
const minimized = computed(() => configStore.config?.App.BootMinimized)
const minimizedLoading = ref(false)

onMounted(() => configStore.fetchConfig())

async function readAutoStart() {
  const result = await Boot.IsEnabled()
  return result.Success && typeof result.Data === 'boolean' ? result.Data : null
}

async function onMinimizedChange(next: string | number | boolean) {
  if (typeof next !== 'boolean' || !configStore.config) return
  const prev = configStore.config.App.BootMinimized
  minimizedLoading.value = true
  try {
    configStore.config.App.BootMinimized = next
    const res = await configStore.saveConfig()
    if (!res?.Success) {
      configStore.config.App.BootMinimized = prev
      Message.error(res?.Message || '未能保存自启时最小化设置')
    }
  } catch {
    configStore.config.App.BootMinimized = prev
    Message.error('未能保存自启时最小化设置')
  } finally {
    minimizedLoading.value = false
  }
}
</script>

<template>
  <DeviceSwitch
    title="开机自启"
    description="登录 Windows 时启动 LongCore。"
    :read="readAutoStart"
    :write="(on) => (on ? Boot.Enable() : Boot.Disable())"
  >
    <setting-card-component title="自启时最小化" description="在托盘运行，双击图标打开窗口。">
      <template #extra>
        <span v-if="minimized === undefined" class="control-note">未读到设置</span>
        <a-switch
          v-else
          aria-label="自启时最小化"
          :model-value="minimized"
          :loading="minimizedLoading"
          @change="onMinimizedChange($event)"
        >
          <template #checked-icon>
            <icon-check />
          </template>
          <template #unchecked-icon>
            <icon-close />
          </template>
        </a-switch>
      </template>
    </setting-card-component>
  </DeviceSwitch>
</template>
