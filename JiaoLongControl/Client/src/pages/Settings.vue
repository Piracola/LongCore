<script setup lang="ts">
import { ref } from 'vue'
import { Monitor, Power, Fan, Keyboard, FileText } from '@lucide/vue'
import HardwareHeader from '@/components/common/HardwareHeader.vue'
import systemImage from '@/assets/system-module.webp'
import { useConfigStore } from '@/stores/config'
import SettingToggle from '@/components/common/SettingToggle.vue'
import LogoLight from './Settings/components/LogoLight.vue'
import GPUDirectConnection from './Settings/components/GPUDirectConnection.vue'
import PawnIODriverMode from './Settings/components/PawnIODriverMode.vue'
import ThemeSetting from './Settings/components/ThemeSetting.vue'
import BootAutoStart from './Settings/components/BootAutoStart.vue'
import FanBehavior from './Settings/components/FanBehavior.vue'
import LogSettings from './Settings/components/LogSettings.vue'
import PageShell from '@/components/common/PageShell.vue'

const sections = [
  { id: 'general', title: '外观与硬件', icon: Monitor },
  { id: 'auto', title: '启动与自动应用', icon: Power },
  { id: 'fan', title: '风扇与过温保护', icon: Fan },
  { id: 'system', title: '热键与电源', icon: Keyboard },
  { id: 'log', title: '日志', icon: FileText },
] as const
const active = ref<string>('general')
const configStore = useConfigStore()
const themeNames = { light: '白色', dark: '深灰', system: '跟随系统' }
const stateName = (value?: boolean) => (value === undefined ? null : value ? '已开启' : '已关闭')
const toggleCards = [
  {
    group: 'auto',
    title: '启动时应用风扇曲线',
    description: '根据保存的风扇曲线和接管设置恢复控制。',
    configPath: 'App.BootAdvancedFanControlSystem',
  },
  {
    group: 'fan',
    title: '风扇曲线合并',
    description: '两路风扇都参考较热一侧的温度调速，仍各自使用对应的曲线。',
    configPath: 'Fan.FanCurveMerge',
  },
  {
    group: 'auto',
    title: '启动时应用 CPU 参数',
    description: '使用已保存的功耗、频率和温度上限。',
    configPath: 'App.BootAdvancedCPUSystem',
  },
  {
    group: 'auto',
    title: '启动时应用 GPU 参数',
    description: '按保存的值锁定核心和显存频率。',
    configPath: 'App.BootAdvancedGPUSystem',
  },
  {
    group: 'auto',
    title: '启动时应用全核曲线偏移',
    description: '仅应用 SMU 的全核偏移，逐核参数仍需手动应用。',
    configPath: 'App.BootSetRyzenSumCurveOptimizerAll',
  },
  {
    group: 'safety',
    title: '过温保护',
    get description() {
      const s = configStore.config?.Safety
      const condition =
        s &&
        [
          s.ThermalWatchdogTempC,
          s.ThermalWatchdogSustainS,
          s.ThermalWatchdogReleaseC,
          s.ThermalWatchdogReleaseS,
        ].every(Number.isFinite)
          ? `CPU 温度达到 ${s.ThermalWatchdogTempC} °C 并持续 ${s.ThermalWatchdogSustainS} 秒后触发，降至 ${s.ThermalWatchdogReleaseC} °C 并持续 ${s.ThermalWatchdogReleaseS} 秒后恢复。`
          : 'CPU 持续过热时触发，降温后恢复。'
      return condition + '保护期间关闭睿频，自定义功耗下还会降低温度上限。风扇转速不受影响。'
    },
    configPath: 'Safety.ThermalWatchdogEnabled',
  },
  {
    group: 'system',
    title: 'Fn 切档联动',
    description:
      '按 Fn 热键切档时，LongCore 同步模式、退出自定义功耗并取消噪音封顶。关闭后仍可用热键切档。',
    configPath: 'App.HotkeyEnabled',
  },
  {
    group: 'system',
    title: '联动 Windows 电源计划',
    description: '办公对应节电，游戏对应平衡，狂飙对应高性能。',
    configPath: 'App.SyncWindowsPowerPlan',
  },
]

function inGroup(group: string) {
  return toggleCards.filter((c) => c.group === group)
}
</script>

<template>
  <PageShell title="系统设置" hide-title>
    <HardwareHeader
      :image="systemImage"
      title="系统设置"
      detail="LongCore"
      :metrics="[
        {
          label: '界面主题',
          value: configStore.config?.App.Theme ? themeNames[configStore.config.App.Theme] : null,
        },
        { label: 'Fn 切档联动', value: stateName(configStore.config?.App.HotkeyEnabled) },
        { label: '电源计划联动', value: stateName(configStore.config?.App.SyncWindowsPowerPlan) },
      ]"
    />
    <div class="settings-grid">
      <div role="group" aria-label="设置分类" class="settings-menu panel-card">
        <button
          v-for="section in sections"
          :key="section.id"
          type="button"
          :aria-pressed="active === section.id"
          :aria-controls="'settings-' + section.id"
          @click="active = section.id"
        >
          <component :is="section.icon" :size="20" aria-hidden="true" />{{ section.title }}
        </button>
      </div>
      <div>
        <section
          v-for="section in sections"
          v-show="active === section.id"
          :id="'settings-' + section.id"
          :key="section.id"
          :aria-label="section.title"
          class="panel-card settings-group"
        >
          <h2 class="section-label">{{ section.title }}</h2>
          <template v-if="section.id === 'general'">
            <ThemeSetting />
            <LogoLight />
            <GPUDirectConnection />
            <PawnIODriverMode />
          </template>
          <BootAutoStart v-if="section.id === 'auto'" />
          <SettingToggle
            v-for="card in inGroup(section.id)"
            :key="card.configPath"
            :title="card.title"
            :description="card.description"
            :config-path="card.configPath"
          />
          <template v-if="section.id === 'fan'">
            <FanBehavior />
            <SettingToggle
              v-for="card in inGroup('safety')"
              :key="card.configPath"
              :title="card.title"
              :description="card.description"
              :config-path="card.configPath"
            />
          </template>
          <LogSettings v-if="section.id === 'log'" />
        </section>
      </div>
    </div>
  </PageShell>
</template>
<style scoped lang="scss">
.settings-grid {
  display: grid;
  grid-template-columns: clamp(215px, 21vw, 300px) minmax(0, 1fr);
  gap: var(--panel-gap);
  align-items: start;
}
.settings-menu {
  padding: 10px;
  display: grid;
  gap: 5px;
  position: sticky;
  top: 12px;
}
.settings-menu button {
  display: flex;
  align-items: center;
  gap: 12px;
  border-radius: var(--radius-md);
  padding: 14px;
  cursor: pointer;
  font-size: 16px;
  font-weight: 600;
  color: var(--muted);
}
.settings-menu button:hover {
  background: var(--color-overlay);
}
.settings-menu button[aria-pressed='true'] {
  color: white;
  background: var(--action-blue);
}
.settings-group {
  padding-inline: var(--panel-padding);
}
.section-label {
  margin: 0;
  padding-block: 18px;
}
@media (max-width: 900px) {
  .settings-grid {
    grid-template-columns: minmax(0, 1fr);
  }
  .settings-menu {
    grid-template-columns: repeat(5, minmax(0, 1fr));
    position: static;
  }
  .settings-menu button {
    font-size: 14px;
    justify-content: center;
    padding: 10px 4px;
    gap: 6px;
  }
}
</style>
