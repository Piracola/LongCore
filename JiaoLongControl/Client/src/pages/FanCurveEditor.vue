<script lang="ts" setup>
import FanSpeed from '@/components/common/FanSpeed.vue'
import PageShell from '@/components/common/PageShell.vue'
import CompositeSteps from '@/components/common/CompositeSteps.vue'
import { useFanCurveEditor } from '@/composables/useFanCurveEditor'

const {
  activeTab,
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

function formatSavedAt(value: number | null) {
  if (value === null) return '尚未修改'
  return new Date(value).toLocaleTimeString('zh-CN', { hour12: false })
}
</script>

<template>
  <PageShell
    title="风扇曲线编辑器"
    subtitle="拖动节点编辑 CPU/GPU 曲线；运行状态、保存结果与当前控制策略始终可见。"
  >
    <div class="w-full space-y-6">
      <div class="curve-status" role="status" aria-live="polite">
        <div>
          <span class="k">当前曲线</span>
          <strong>{{ activeTab }} 曲线</strong>
        </div>
        <div>
          <span class="k">当前策略</span>
          <strong>{{ strategyLabel }}</strong>
        </div>
        <div>
          <span class="k">配置状态</span>
          <strong>{{
            saveState === 'saving'
              ? '保存中…'
              : saveState === 'error'
                ? '保存失败'
                : saveState === 'saved'
                  ? '已保存'
                  : '未保存'
          }}</strong>
        </div>
        <div>
          <span class="k">最后保存</span>
          <strong class="tnum">{{ formatSavedAt(lastSavedAt) }}</strong>
        </div>
      </div>
      <div v-if="locked" class="curve-gate">
        <span>
          当前为固件档位，风扇由 EC 固件表管理。曲线编辑仅对「自定义」档位开放， 请先在概览页切换。
        </span>
      </div>
      <a-card class="ceiling-card" :bordered="false">
        <div class="ceiling-head">
          <div class="ceiling-head-text">
            <div class="ceiling-title">
              噪音封顶
              <a-tag
                v-if="ceilingEnabled"
                :color="ceilingApplied === true ? 'green' : 'orange'"
                bordered
                class="ceiling-tag"
              >
                {{
                  ceilingApplied === true
                    ? '生效中'
                    : ceilingApplied === false
                      ? '未确认'
                      : '未读到'
                }}
              </a-tag>
            </div>
            <div class="sub-info">{{ ceilingHint }}</div>
          </div>
          <a-switch
            :model-value="ceilingEnabled"
            :loading="ceilingBusy"
            :disabled="ceilingAutoBusy || ceilingApplyInFlight"
            :before-change="handleCeilingToggle"
            class="switch-accent"
          />
        </div>

        <div class="ceiling-rows">
          <div class="ceiling-row">
            <span class="ceiling-label">转速上限</span>
            <a-slider
              v-model="ceilingRpm"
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

        <div class="sub-info ceiling-note">
          开启后两路风扇都不超过上面的转速，温度由 CPU 降频守住（会掉一点帧率，这是用性能换安静）。
          降频要占用「自定义功耗」子状态，所以生效期间概览页显示「自定义」；切到三档会关闭封顶，
          要恢复安静请重新开启；开启「启动时自动应用」时下次启动会恢复。
        </div>
      </a-card>

      <a-card class="fan-curve-card" :bordered="false" @click="closeMenu">
        <div class="header-info">
          <!-- 左侧：CPU/GPU 切换及移除设置 -->
          <div class="info-section">
            <a-space size="medium">
              <a-radio-group
                v-model="activeTab"
                type="button"
                :class="['radio-group-dark', activeTab === 'GPU' ? 'radio-gpu' : '']"
                @change="onTabChange"
              >
                <a-radio value="CPU">CPU 曲线</a-radio>
                <a-radio value="GPU">GPU 曲线</a-radio>
              </a-radio-group>
              <a-popconfirm
                content="把 CPU / GPU 两条曲线都恢复为出厂默认？当前曲线将被覆盖，服务开关不受影响。"
                ok-text="恢复默认"
                cancel-text="取消"
                type="warning"
                @ok="resetToDefaults"
              >
                <button
                  class="btn-ghost btn-apply-sm"
                  :disabled="locked"
                  title="CPU/GPU 曲线恢复出厂值并保存（曲线服务开关不受影响）"
                >
                  恢复默认
                </button>
              </a-popconfirm>
              <button
                class="btn-danger btn-apply-sm"
                :disabled="locked"
                title="停曲线服务 + 撤掉手动掩码 + 关闭开机自动拉起，把风扇交还 EC 固件温控"
                @click="handleHandoffToEc"
              >
                交还 EC 固件温控
              </button>
            </a-space>
          </div>
          <div class="control-section">
            <a-space size="medium">
              <a-tag :color="isServiceRunning ? 'green' : 'gray'" bordered class="status-tag">
                <template #icon>
                  <div :class="['status-dot', { active: isServiceRunning }]"></div>
                </template>
                {{ isServiceRunning ? '运行中' : '已停止' }}
              </a-tag>

              <a-switch
                :model-value="isServiceRunning"
                :loading="serviceLoading"
                :disabled="locked"
                :before-change="handleServiceToggle"
                class="switch-accent"
              />
            </a-space>
          </div>
          <div class="help-section sub-info">拖拽节点调整 / 右键管理节点</div>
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
                <stop offset="0%" stop-color="#60a5fa" stop-opacity="0.18" />
                <stop offset="100%" stop-color="#60a5fa" stop-opacity="0.0" />
              </linearGradient>
              <linearGradient id="gpu-glow" x1="0" y1="0" x2="0" y2="1">
                <stop offset="0%" stop-color="#10B981" stop-opacity="0.25" />
                <stop offset="100%" stop-color="#10B981" stop-opacity="0.0" />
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
                style="stroke: color-mix(in srgb, var(--color-text-main) 3%, transparent)"
                stroke-dasharray="3"
              />
              <line
                v-for="i in 11"
                :key="'h-' + i"
                :x1="padding.left"
                :y1="safeMapY(speedRange[0]! + ((i - 1) * (speedRange[1]! - speedRange[0]!)) / 10)"
                :x2="width - padding.right"
                :y2="safeMapY(speedRange[0]! + ((i - 1) * (speedRange[1]! - speedRange[0]!)) / 10)"
                style="stroke: color-mix(in srgb, var(--color-text-main) 3%, transparent)"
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
                style="fill: color-mix(in srgb, var(--color-text-main) 30%, transparent)"
                font-size="9"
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
                style="fill: color-mix(in srgb, var(--color-text-main) 30%, transparent)"
                font-size="9"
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
              :stroke="activeTab === 'CPU' ? '#60a5fa' : '#10B981'"
              stroke-width="2.5"
              stroke-linejoin="round"
              stroke-linecap="round"
            />
            <g v-for="(p, index) in currentPoints" :key="index">
              <circle
                :cx="safeMapX(p.temp)"
                :cy="safeMapY(p.speed)"
                r="14"
                fill="transparent"
                cursor="pointer"
                @mousedown.stop="onDragStart(index, $event)"
                @contextmenu.prevent.stop="openContextMenu(index, $event)"
              />
              <circle
                :cx="safeMapX(p.temp)"
                :cy="safeMapY(p.speed)"
                r="5"
                :fill="activeTab === 'CPU' ? '#60a5fa' : '#10B981'"
                stroke="#fff"
                stroke-width="1.5"
                style="pointer-events: none"
              />
              <text
                v-if="draggingIndex === index"
                :x="safeMapX(p.temp)"
                :y="safeMapY(p.speed) - 15"
                text-anchor="middle"
                fill="#ffffff"
                font-size="10"
                font-weight="bold"
                font-family="monospace"
                style="pointer-events: none; text-shadow: 0 0 4px rgba(0, 0, 0, 0.8)"
              >
                {{ p.temp }}°C / {{ p.speed }} RPM
              </text>
            </g>
          </svg>

          <div v-else class="loading-state">
            <a-spin :size="20" />
            <span class="ml-2 text-xs text-gray-500">{{
              width === 0 ? '初始化编辑器视图...' : '数据失效'
            }}</span>
          </div>
        </div>
        <div
          v-if="menuVisible"
          class="context-menu"
          :style="menuStyle"
          @click.stop
          @contextmenu.prevent
        >
          <div class="menu-item" @click="onAddNode">在此处右侧添加节点</div>
          <div
            class="menu-item border-t border-ink/[0.03]"
            :class="{ disabled: !canDelete }"
            @click="onRemoveNode"
          >
            删除当前节点
          </div>
          <div class="menu-item border-t border-ink/[0.03]" @click="openEditModal">
            编辑精确数值
          </div>
        </div>
        <a-modal
          v-model:visible="showEdit"
          title="编辑转速节点"
          :mask-closable="false"
          @ok="onEditConfirm"
        >
          <a-space
            v-if="selectedIndex !== null"
            direction="vertical"
            size="large"
            style="width: 100%"
          >
            <a-input-number
              v-model="editForm.temp"
              :min="getMinTemp(selectedIndex)"
              :max="getMaxTemp(selectedIndex)"
              style="width: 100%"
            >
              <template #prepend>温度 (°C)</template>
            </a-input-number>
            <a-input-number
              v-model="editForm.speed"
              :min="speedRange[0]"
              :max="speedRange[1]"
              style="width: 100%"
            >
              <template #prepend>转速 (RPM)</template>
            </a-input-number>
          </a-space>
        </a-modal>
      </a-card>
      <CompositeSteps
        :steps="composite.state.value.steps"
        :partial="composite.state.value.partialApplied"
        :message="composite.state.value.message"
      />
      <FanSpeed></FanSpeed>
    </div>
  </PageShell>
</template>

<style lang="scss" scoped>
.curve-status {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  border: 1px solid var(--hair);
  border-radius: var(--radius-lg);
  background: var(--bg-panel);
  overflow: hidden;

  > div {
    display: flex;
    flex-direction: column;
    gap: 5px;
    padding: 12px 14px;
    border-right: 1px solid var(--hair);

    &:last-child {
      border-right: 0;
    }
  }

  .k {
    color: var(--weak);
    font-size: 10px;
    letter-spacing: 0.08em;
    text-transform: uppercase;
  }

  strong {
    color: var(--ink);
    font-size: 12px;
    font-weight: 600;
  }
}

.ceiling-card {
  background: var(--bg-panel) !important;
  border: 1px solid var(--hair) !important;
  border-radius: var(--radius-lg) !important;

  :deep(.arco-card-body) {
    padding: 14px 16px;
  }
}

.ceiling-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 16px;
}

.ceiling-head-text {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}

.ceiling-title {
  display: flex;
  align-items: center;
  gap: 8px;
  color: var(--ink);
  font-size: 13px;
  font-weight: 600;
}

.ceiling-tag {
  font-size: 10px;
}

.ceiling-rows {
  display: flex;
  flex-direction: column;
  gap: 10px;
  margin-top: 14px;
}

.ceiling-row {
  display: grid;
  grid-template-columns: 60px minmax(0, 1fr) 86px;
  align-items: center;
  gap: 12px;
}

.ceiling-label {
  color: var(--weak);
  font-size: 11px;
}

.ceiling-value {
  color: var(--ink);
  font-size: 12px;
  text-align: right;
  font-variant-numeric: tabular-nums;
}

.ceiling-slider {
  min-width: 0;
}

.ceiling-auto {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  margin-top: 14px;
  padding-top: 12px;
  border-top: 1px solid var(--hair);
}

.ceiling-auto-text {
  display: flex;
  flex-direction: column;
  gap: 3px;
  min-width: 0;
}

.ceiling-auto-label {
  color: var(--ink);
  font-size: 12px;
  font-weight: 600;
}

.ceiling-auto-hint {
  color: var(--weak);
  font-size: 11px;
  line-height: 1.5;
}

.ceiling-note {
  margin-top: 12px;
  color: var(--weak);
  font-size: 11px;
  line-height: 1.6;
}

.fan-curve-card {
  height: 400px;
  position: relative;
  user-select: none;
  background: var(--bg-panel) !important;
  border: 1px solid var(--hair) !important;
  border-radius: var(--radius-lg);
  box-shadow: none;

  :deep(.arco-card-body) {
    height: 100%;
    padding: 0;
    display: flex;
    flex-direction: column;
  }
}

.header-info {
  padding: 12px 20px;
  border-bottom: 1px solid var(--color-line-soft);
  display: flex;
  justify-content: space-between;
  align-items: center;
  font-size: 12px;
  color: color-mix(in srgb, var(--color-text-main) 85%, transparent);
  height: 54px;

  .info-section {
    flex: 1.5;
    display: flex;
    align-items: center;
  }

  .control-section {
    flex: 1;
    display: flex;
    justify-content: center;
    align-items: center;

    .status-tag {
      display: flex;
      align-items: center;
      background-color: color-mix(in srgb, var(--color-text-main) 2%, transparent) !important;
      border: 1px solid var(--color-line-soft) !important;
      color: color-mix(in srgb, var(--color-text-main) 60%, transparent);
      height: 24px;
      padding: 0 8px;
    }

    .status-dot {
      width: 6px;
      height: 6px;
      border-radius: 50%;
      background-color: #86909c;
      margin-right: 6px;
      transition: background-color var(--dur-fast) var(--ease-out);

      /* 静态绿点即够: 颜色已经表达了运行状态。
       * 原实现是 box-shadow 逐帧重绘的 2s 无限脉冲 —— 纯装饰且不可合成。 */
      &.active {
        background-color: #00b42a;
      }
    }
  }

  .help-section {
    flex: 1;
    text-align: right;
  }

  .sub-info {
    color: color-mix(in srgb, var(--color-text-main) 40%, transparent);
  }
}

.svg-container {
  flex: 1;
  width: 100%;
  position: relative;
  overflow: hidden;
  background: transparent;

  .loading-state {
    width: 100%;
    height: 100%;
    display: flex;
    align-items: center;
    justify-content: center;
    color: color-mix(in srgb, var(--color-text-main) 40%, transparent);
    font-size: 13px;
  }
}

.context-menu {
  position: absolute;
  z-index: 999;
  background: var(--bg-raised);
  border-radius: 6px;
  box-shadow: 0 8px 24px var(--color-shadow-pop);
  border: 1px solid var(--color-line);
  min-width: 140px;
  padding: 4px 0;
  /* 入场: 从触发点缩放生长(origin 由 menuStyle 内联 transform-origin 指定) */
  opacity: 1;
  transform: scale(1);
  transition:
    opacity var(--dur-fast) var(--ease-out),
    transform var(--dur-fast) var(--ease-out);

  @starting-style {
    opacity: 0;
    transform: scale(0.96);
  }

  .menu-item {
    padding: 8px 16px;
    cursor: pointer;
    font-size: 12px;
    color: color-mix(in srgb, var(--color-text-main) 80%, transparent);
    transition:
      background-color var(--dur-fast) var(--ease-out),
      color var(--dur-fast) var(--ease-out),
      transform var(--dur-press) var(--ease-out);

    &:hover {
      background: rgba(138, 43, 226, 0.15);
      color: #a855f7;
    }

    &:active {
      transform: scale(0.98);
    }

    &.disabled {
      color: color-mix(in srgb, var(--color-text-main) 25%, transparent);
      cursor: not-allowed;
      background: transparent !important;
    }
  }
}
:deep(.radio-group-dark.arco-radio-group-button) {
  background-color: color-mix(in srgb, var(--color-text-main) 3%, transparent) !important;
  border: 1px solid var(--color-line-soft) !important;
  border-radius: 8px !important;
  padding: 2px !important;

  .arco-radio-button {
    background-color: transparent !important;
    border: none !important;
    color: color-mix(in srgb, var(--color-text-main) 50%, transparent) !important;
    border-radius: 6px !important;
    font-weight: 500 !important;
    font-size: 11px !important;
    transition:
      background-color var(--dur-fast) var(--ease-out),
      color var(--dur-fast) var(--ease-out) !important;
    padding: 0 10px !important;
    height: 24px !important;
    line-height: 24px !important;

    &:not(.arco-radio-button-checked):hover {
      background-color: var(--color-line-soft) !important;
      color: color-mix(in srgb, var(--color-text-main) 80%, transparent) !important;
    }

    &.arco-radio-button-checked {
      background-color: var(--accent) !important;
      color: var(--accent-ink) !important;
    }
  }
}

:deep(.arco-radio-group-button) {
  .arco-radio-button.arco-radio-button-checked {
    background-color: var(--accent) !important;
    color: var(--accent-ink) !important;
    box-shadow: none !important;
  }
}

:deep(.arco-modal) {
  background-color: var(--color-panel-bg) !important;
  border: 1px solid var(--color-line) !important;
  border-radius: 12px !important;
  box-shadow: 0 12px 36px var(--color-shadow-pop) !important;

  .arco-modal-header {
    border-bottom: 1px solid var(--color-line-soft) !important;
    .arco-modal-title {
      color: var(--color-text-main) !important;
      font-size: 13px !important;
    }
  }

  .arco-input-number {
    background-color: var(--color-panel-elevated) !important;
    border: 1px solid var(--color-line-soft) !important;
    color: var(--color-text-main) !important;
    border-radius: 8px !important;
    overflow: hidden;

    .arco-input-number-prepend {
      background-color: var(--color-panel-bg) !important;
      border-right: 1px solid var(--color-line-soft) !important;
      color: color-mix(in srgb, var(--color-text-main) 50%, transparent) !important;
      font-size: 11px !important;
    }
  }

  .arco-modal-footer {
    border-t: 1px solid var(--color-line-soft) !important;
  }
}

/* ===== 动效令牌驱动的局部过渡 (替代原 transition-all) ===== */
.tok-btn {
  transition:
    background-color var(--dur-fast) var(--ease-out),
    color var(--dur-fast) var(--ease-out),
    border-color var(--dur-fast) var(--ease-out),
    transform var(--dur-press) var(--ease-out);
}

.tok-btn:active {
  transform: scale(0.97);
}

.svg-placeholder {
  display: grid;
  place-items: center;
  min-height: 220px;
  color: var(--weak);
  font-size: 12px;
  text-align: center;
}

.curve-gate {
  font-size: 12px;
  line-height: 1.6;
  color: var(--muted);
  background: var(--bg-inset);
  border: 1px solid var(--hair);
  border-radius: var(--radius-md);
  padding: 10px 12px;
}
</style>
