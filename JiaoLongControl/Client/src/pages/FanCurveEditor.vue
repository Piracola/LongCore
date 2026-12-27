<script lang="ts" setup>
import HardwareHeader from '@/components/common/HardwareHeader.vue'
import fanImage from '@/assets/fan-module.webp'
import { useSystemInfoStore } from '@/stores/systemInfo'
import { Fan, Volume1 } from '@lucide/vue'
import { chartTheme } from '@/theme/theme'
import FanSpeed from '@/components/common/FanSpeed.vue'
import PageShell from '@/components/common/PageShell.vue'
import CompositeSteps from '@/components/common/CompositeSteps.vue'
import { useFanCurveEditor } from '@/composables/useFanCurveEditor'

const info = useSystemInfoStore()
const {
  activeTab,
  curvesReady,
  currentPoints,
  currentTempRange,
  speedRange,
  padding,
  containerRef,
  width,
  height,
  draggingIndex,
  menuVisible,
  selectedIndex,
  showEdit,
  editForm,
  isServiceRunning,
  strategyLabel,
  locked,
  serviceLoading,
  saveState,
  lastSavedAt,
  canDelete,
  isValidRender,
  onTabChange,
  handleServiceToggle,
  handleHandoffToEc,
  resetToDefaults,
  ceilingEnabled,
  ceilingRpm,
  ceilingTemp,
  ceilingBusy,
  ceilingApplyInFlight,
  ceilingAutoApply,
  ceilingAutoBusy,
  ceilingAutoApplyHint,
  ceilingApplied,
  ceilingHint,
  ceilingTempRange,
  handleCeilingToggle,
  handleCeilingAutoApplyToggle,
  scheduleCeilingApply,
  composite,
  safeMapX,
  safeMapY,
  polylinePoints,
  polygonPoints,
  onDragStart,
  onSvgMouseMove,
  onDragEnd,
  menuStyle,
  openContextMenu,
  closeMenu,
  getMinTemp,
  getMaxTemp,
  onAddNode,
  onRemoveNode,
  openEditModal,
  onEditConfirm,
} = useFanCurveEditor()

function editNode(index: number) {
  selectedIndex.value = index
  openEditModal()
}

function selectCurve(name: 'CPU' | 'GPU') {
  activeTab.value = name
  onTabChange()
}

function formatSavedAt(value: number | null) {
  if (value === null) return '尚未修改'
  return new Date(value).toLocaleTimeString('zh-CN', { hour12: false })
}
</script>

<template>
  <PageShell title="风扇曲线编辑器" hide-title>
    <HardwareHeader
      :image="fanImage"
      title="风扇曲线"
      :detail="strategyLabel"
      :metrics="[
        {
          label: 'CPU 风扇',
          value: info.fanSpeedValue?.CPUFanSpeed,
          unit: 'RPM',
          stale: info.fanSpeed.state === 'stale',
        },
        {
          label: 'GPU 风扇',
          value: info.fanSpeedValue?.GPUFanSpeed,
          unit: 'RPM',
          stale: info.fanSpeed.state === 'stale',
        },
        {
          label: 'CPU 温度',
          value: info.cpuTempValue,
          unit: '°C',
          stale: info.cpuTemp.state === 'stale',
        },
        {
          label: 'GPU 温度',
          value: info.gpuTemp,
          unit: '°C',
          stale: info.gpuDynamic.state === 'stale',
        },
      ]"
    />
    <div class="control-grid">
      <section class="panel-card fan-curve-card" @click="closeMenu" @keydown.esc="closeMenu">
        <div class="header-info">
          <div class="curve-tabs" role="group" aria-label="编辑曲线">
            <button
              v-for="name in ['CPU', 'GPU'] as const"
              :key="name"
              type="button"
              :aria-pressed="activeTab === name"
              @click="selectCurve(name)"
            >
              {{ name }} 曲线
            </button>
          </div>
          <span class="control-note" role="status">{{
            !curvesReady
              ? saveState === 'error'
                ? '未读到曲线设置'
                : '正在读取…'
              : saveState === 'saving'
                ? '正在保存…'
                : saveState === 'error'
                  ? '保存失败'
                  : saveState === 'saved'
                    ? '已保存 ' + formatSavedAt(lastSavedAt)
                    : '修改后自动保存'
          }}</span>
          <a-popconfirm
            content="恢复两条默认曲线？现有 CPU 和 GPU 曲线会被覆盖，风扇控制方式保持不变。"
            ok-text="恢复默认"
            cancel-text="取消"
            type="warning"
            @ok="resetToDefaults"
          >
            <button type="button" class="btn-ghost" :disabled="locked || !curvesReady">
              恢复默认曲线
            </button>
          </a-popconfirm>
        </div>
        <div ref="containerRef" class="svg-container">
          <svg
            v-if="isValidRender"
            :width="width"
            :height="height"
            @mousemove="onSvgMouseMove"
            @mouseup="onDragEnd"
            @mouseleave="onDragEnd"
          >
            <defs>
              <linearGradient id="cpu-glow" x1="0" y1="0" x2="0" y2="1">
                <stop offset="0%" :stop-color="chartTheme.cpu" stop-opacity="0.18" />
                <stop offset="100%" :stop-color="chartTheme.cpu" stop-opacity="0.0" />
              </linearGradient>
              <linearGradient id="gpu-glow" x1="0" y1="0" x2="0" y2="1">
                <stop offset="0%" :stop-color="chartTheme.gpu" stop-opacity="0.25" />
                <stop offset="100%" :stop-color="chartTheme.gpu" stop-opacity="0.0" />
              </linearGradient>
            </defs>

            <g class="grid">
              <line
                v-for="i in 11"
                :key="'v-' + i"
                :x1="
                  safeMapX(
                    currentTempRange[0]! +
                      ((i - 1) * (currentTempRange[1]! - currentTempRange[0]!)) / 10,
                  )
                "
                :y1="padding.top"
                :x2="
                  safeMapX(
                    currentTempRange[0]! +
                      ((i - 1) * (currentTempRange[1]! - currentTempRange[0]!)) / 10,
                  )
                "
                :y2="height - padding.bottom"
                style="stroke: var(--hair)"
                stroke-dasharray="3"
              />
              <line
                v-for="i in 11"
                :key="'h-' + i"
                :x1="padding.left"
                :y1="safeMapY(speedRange[0]! + ((i - 1) * (speedRange[1]! - speedRange[0]!)) / 10)"
                :x2="width - padding.right"
                :y2="safeMapY(speedRange[0]! + ((i - 1) * (speedRange[1]! - speedRange[0]!)) / 10)"
                style="stroke: var(--hair)"
                stroke-dasharray="3"
              />
            </g>

            <g class="labels" style="user-select: none; pointer-events: none">
              <text
                v-for="i in 6"
                :key="'xl-' + i"
                :x="
                  safeMapX(
                    currentTempRange[0]! +
                      ((i - 1) * (currentTempRange[1]! - currentTempRange[0]!)) / 5,
                  )
                "
                :y="height - 12"
                text-anchor="middle"
                style="fill: var(--muted)"
                font-size="12"
                font-family="monospace"
              >
                {{
                  Math.round(
                    currentTempRange[0]! +
                      ((i - 1) * (currentTempRange[1]! - currentTempRange[0]!)) / 5,
                  )
                }}°C
              </text>
              <text
                v-for="i in 6"
                :key="'yl-' + i"
                :x="padding.left - 12"
                :y="
                  safeMapY(speedRange[0]! + ((i - 1) * (speedRange[1]! - speedRange[0]!)) / 5) + 3
                "
                text-anchor="end"
                style="fill: var(--muted)"
                font-size="12"
                font-family="monospace"
              >
                {{ Math.round(speedRange[0]! + ((i - 1) * (speedRange[1]! - speedRange[0]!)) / 5) }}
              </text>
            </g>
            <polygon
              :points="polygonPoints"
              :fill="activeTab === 'CPU' ? 'url(#cpu-glow)' : 'url(#gpu-glow)'"
            />
            <polyline
              :points="polylinePoints"
              fill="none"
              :stroke="activeTab === 'CPU' ? chartTheme.cpu : chartTheme.gpu"
              stroke-width="2.5"
              stroke-linejoin="round"
              stroke-linecap="round"
            />
            <g v-for="(p, index) in currentPoints" :key="index">
              <circle
                :cx="safeMapX(p.temp)"
                :cy="safeMapY(p.speed)"
                r="14"
                tabindex="0"
                role="button"
                :aria-label="`编辑节点 ${p.temp} °C，${p.speed} RPM`"
                fill="transparent"
                cursor="pointer"
                @keydown.enter.prevent="editNode(index)"
                @keydown.space.prevent="editNode(index)"
                @mousedown.stop="onDragStart(index, $event)"
                @contextmenu.prevent.stop="openContextMenu(index, $event)"
              />
              <circle
                :cx="safeMapX(p.temp)"
                :cy="safeMapY(p.speed)"
                r="5"
                :fill="activeTab === 'CPU' ? chartTheme.cpu : chartTheme.gpu"
                stroke="#fff"
                stroke-width="1.5"
                style="pointer-events: none"
              />
              <text
                v-if="draggingIndex === index"
                :x="safeMapX(p.temp)"
                :y="safeMapY(p.speed) - 15"
                text-anchor="middle"
                fill="var(--ink)"
                font-size="13"
                font-weight="bold"
                font-family="monospace"
                style="
                  pointer-events: none;
                  paint-order: stroke;
                  stroke: var(--bg-panel);
                  stroke-width: 4;
                "
              >
                {{ p.temp }}°C / {{ p.speed }} RPM
              </text>
            </g>
          </svg>

          <div v-else class="loading-state">
            <a-spin v-if="saveState !== 'error'" :size="20" />
            <span class="ml-2 control-note">{{
              saveState === 'error' ? '无法读取曲线，请重新打开此页面。' : '正在加载曲线…'
            }}</span>
          </div>
          <div
            v-if="menuVisible"
            class="context-menu"
            :style="menuStyle"
            @click.stop
            @contextmenu.prevent
          >
            <button type="button" class="menu-item" @click="onAddNode">在右侧添加节点</button>
            <button type="button" class="menu-item" :disabled="!canDelete" @click="onRemoveNode">
              删除节点
            </button>
            <button type="button" class="menu-item" @click="openEditModal">编辑数值</button>
          </div>
        </div>
        <a-modal
          v-model:visible="showEdit"
          ok-text="保存"
          cancel-text="取消"
          title="编辑转速节点"
          :mask-closable="false"
          :on-before-ok="onEditConfirm"
        >
          <a-space
            v-if="selectedIndex !== null"
            direction="vertical"
            size="large"
            style="width: 100%"
          >
            <a-input-number
              v-model="editForm.temp"
              aria-label="节点温度（°C）"
              :precision="0"
              :min="getMinTemp(selectedIndex)"
              :max="getMaxTemp(selectedIndex)"
              style="width: 100%"
            >
              <template #prepend>温度 (°C)</template>
            </a-input-number>
            <a-input-number
              v-model="editForm.speed"
              aria-label="节点转速（RPM）"
              :precision="0"
              :min="speedRange[0]"
              :max="speedRange[1]"
              style="width: 100%"
            >
              <template #prepend>转速 (RPM)</template>
            </a-input-number>
          </a-space>
        </a-modal>

        <div class="guide control-note">
          <span>转速（RPM）</span><span>拖动节点调整转速，右键管理节点，回车编辑数值</span>
        </div>
      </section>
      <aside class="control-stack">
        <section class="panel-card control-panel">
          <div class="ceiling-head">
            <h2 class="section-label"><Fan />应用内曲线</h2>
            <span v-if="isServiceRunning === null" class="control-note">状态未确认</span>
            <a-switch
              v-else
              :model-value="isServiceRunning"
              aria-label="应用内曲线"
              :loading="serviceLoading"
              :disabled="locked || composite.isBusy.value"
              :before-change="handleServiceToggle"
            />
          </div>
          <p class="control-note">关闭后由电脑内置的 EC 自动温控，同时关闭噪音封顶。</p>
          <a-popconfirm
            content="交还 EC 温控？将停止应用内曲线，关闭噪音封顶和曲线自动启动。"
            type="warning"
            ok-text="交还 EC 温控"
            cancel-text="取消"
            @ok="handleHandoffToEc"
          >
            <button
              type="button"
              class="btn-ghost w-full mt-3"
              :disabled="locked || serviceLoading || composite.isBusy.value"
            >
              交还 EC 温控
            </button>
          </a-popconfirm>
        </section>
        <section class="panel-card control-panel">
          <div class="ceiling-head">
            <h2 class="section-label"><Volume1 />噪音封顶</h2>
            <a-switch
              :model-value="ceilingEnabled"
              aria-label="噪音封顶"
              :loading="ceilingBusy"
              :disabled="ceilingAutoBusy || ceilingApplyInFlight"
              :before-change="handleCeilingToggle"
            />
          </div>
          <p class="control-note" :class="{ warn: ceilingEnabled && !ceilingApplied }">
            {{ ceilingHint }}
          </p>
          <div class="ceiling-rows">
            <div class="ceiling-row">
              <span class="ceiling-label">转速上限</span>
              <a-slider
                v-model="ceilingRpm"
                aria-label="转速上限"
                :min="speedRange[0]"
                :max="speedRange[1]"
                :step="100"
                class="ceiling-slider"
                @change="scheduleCeilingApply"
              />
              <span class="ceiling-value tnum">{{ ceilingRpm }} RPM</span>
            </div>
            <div class="ceiling-row">
              <span class="ceiling-label">温度上限</span>
              <a-slider
                v-model="ceilingTemp"
                aria-label="温度上限"
                :min="ceilingTempRange[0]"
                :max="ceilingTempRange[1]"
                :step="1"
                class="ceiling-slider"
                @change="scheduleCeilingApply"
              />
              <span class="ceiling-value tnum">{{ ceilingTemp }} °C</span>
            </div>
          </div>

          <div class="ceiling-auto">
            <div class="ceiling-auto-text">
              <span class="ceiling-auto-label">启动时自动应用</span>
              <span class="ceiling-auto-hint">{{ ceilingAutoApplyHint }}</span>
            </div>
            <a-switch
              :model-value="ceilingAutoApply"
              :loading="ceilingAutoBusy"
              :disabled="ceilingBusy || ceilingApplyInFlight"
              :before-change="handleCeilingAutoApplyToggle"
              aria-label="启动时自动应用噪音封顶"
              class="switch-accent"
            />
          </div>

          <p class="control-note">
            封顶会启用自定义功耗，可能降低帧率。切换到办公、游戏或狂飙会关闭封顶。
          </p>
        </section>
      </aside>
    </div>
    <CompositeSteps
      :steps="composite.state.value.steps"
      :partial="composite.state.value.partialApplied"
      :message="composite.state.value.message"
    />
    <FanSpeed />
  </PageShell>
</template>
<style scoped lang="scss">
.fan-curve-card {
  min-width: 0;
  align-self: stretch;
  display: flex;
  flex-direction: column;
}
.header-info,
.ceiling-head,
.ceiling-auto,
.guide {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 10px;
}
.header-info,
.guide {
  padding: 14px var(--panel-padding);
  flex-wrap: wrap;
}
.header-info {
  border-bottom: 1px solid var(--hair);
}
.guide {
  border-top: 1px solid var(--hair);
  font-size: 13px;
}
.curve-tabs {
  display: flex;
  background: var(--bg-inset);
  border: 1px solid var(--hair);
  border-radius: var(--radius-lg);
}
.curve-tabs button {
  padding: 8px 22px;
  cursor: pointer;
  font-size: 15px;
  font-weight: 600;
  border-radius: 7px;
}
.curve-tabs [aria-pressed='true'] {
  background: var(--action-blue);
  color: white;
}
.svg-container {
  flex: 1;
  min-height: 325px;
  position: relative;
  overflow: hidden;
}
.svg-container svg {
  position: absolute;
  inset: 0;
}
.svg-container circle:focus-visible {
  outline: 2px solid var(--accent);
}
.context-menu {
  position: absolute;
  z-index: 2;
  width: 154px;
  padding: 5px;
  background: var(--bg-raised);
  border: 1px solid var(--hair);
  border-radius: var(--radius-lg);
  box-shadow: 0 6px 20px var(--color-shadow-pop);
}
.menu-item {
  display: block;
  width: 100%;
  text-align: left;
  padding: 8px;
  border-radius: var(--radius-sm);
  cursor: pointer;
}
.menu-item:hover:not(:disabled) {
  color: var(--accent);
  background: var(--accent-dim);
}
.menu-item:disabled {
  color: var(--weak);
  cursor: not-allowed;
}
.loading-state {
  text-align: center;
  padding: 70px;
}
.ceiling-head {
  margin-bottom: 10px;
}
.ceiling-head .section-label {
  margin: 0;
}
.ceiling-row {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  gap: 14px;
  align-items: center;
  margin-block: 14px;
}
.ceiling-value {
  font-weight: 600;
  color: var(--accent);
  text-align: right;
  min-width: 72px;
}
.ceiling-auto {
  padding-top: 12px;
  margin-block: 12px;
  border-top: 1px solid var(--hair);
}
.ceiling-auto-label {
  font-size: 15px;
  font-weight: 600;
}
.ceiling-auto-hint {
  display: block;
  color: var(--muted);
  margin-top: 4px;
  font-size: 13px;
}
.warn {
  color: var(--temp-hot);
}
</style>
