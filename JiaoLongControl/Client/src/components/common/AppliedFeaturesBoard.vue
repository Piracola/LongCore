<script setup lang="ts">
/**
 * 已应用功能看板（概览页下半页）。
 *
 * 纯渲染：所有状态判定都在 domain/appliedFeatures.ts 的纯函数里（无 DOM 可测），
 * 本组件只按注册表遍历 —— 注册表加一行，这里就多一行，不做任何功能清单硬编码。
 *
 * 两栏语义（v4 第一性原则 1）：
 *   意图 = config.yaml 里的字段路径与值        （用户想让它生效）
 *   实测 = 桥接 getter 的回读值                （硬件里到底是什么）
 * 两者不一致 → 「设置与实测不一致」；读不到 → 「无法验证 / 读取失败」，绝不回退 0/false。
 */
import { computed, onMounted, ref, useTemplateRef, watch } from 'vue'
import { useModeStore } from '@/stores/mode'
import { ArrowUp, ListChecks, RefreshCw, RotateCcw } from '@lucide/vue'
import { featureNote, featureValue } from '@/domain/featureDisplay'
import { Message } from '@arco-design/web-vue'
import CompositeSteps from '@/components/common/CompositeSteps.vue'
import { useAppliedFeatures } from '@/composables/useAppliedFeatures'
import { useFirstVisible } from '@/composables/useFirstVisible'
import {
  pickField,
  groupFeatures,
  type AppliedFeature,
  type FeatureVerdict,
} from '@/domain/appliedFeatures'

interface BoardRow {
  item: AppliedFeature
  verdict: FeatureVerdict
}

const board = useAppliedFeatures()
const mode = useModeStore()
const busy = computed(
  () => mode.syncing || board.loading.value || board.removing.value || board.composite.isBusy.value,
)
// 摘要和回读照常更新，明细表首次可见或键盘导航进入看板时才创建。
const showTable = useFirstVisible(useTemplateRef('tableArea'))

// 概览摘要与明细共用本轮回读，避免再次查询 Windows 计划任务。
const autoStartLabel = computed(() => {
  const read = board.observed.value['system.autostart']
  if (!read && board.loading.value) return '读取中'
  if (read?.state !== 'ok' || typeof read.value !== 'boolean') return '未确认'
  return read.value ? '已开启' : '已关闭'
})
defineExpose({ autoStartLabel })

defineEmits<{ back: [] }>()
const categories = [{ id: '', label: '全部' }, ...groupFeatures()]
const selectedGroup = ref('')
const needsAttention = ref(false)
const technical = ref(false)
const requiresCheck = (row: BoardRow) =>
  ['mismatch', 'read-failed', 'intent-missing', 'hardware-only'].includes(row.verdict.status)
const relevantRows = computed(() =>
  board.rows.value.filter((row) => !selectedGroup.value || row.item.group === selectedGroup.value),
)
const attentionCount = computed(() => relevantRows.value.filter(requiresCheck).length)
const groups = computed(() =>
  groupFeatures()
    .map((group) => ({
      id: group.id,
      label: group.label,
      rows: relevantRows.value.filter(
        (row) => row.item.group === group.id && (!needsAttention.value || requiresCheck(row)),
      ),
    }))
    .filter((group) => group.rows.length),
)

function readValue(item: AppliedFeature) {
  const read = board.observed.value[item.id]
  if (!item.readback || read?.state !== 'ok') return '—'
  return featureValue(item.id, pickField(read.value, item.readback.pick))
}

const confirmRestore = useTemplateRef('confirmRestore')
const pending = ref<BoardRow | null>(null)
const affected = computed(() => (pending.value ? [pending.value.item] : board.restorePlan.value))
const excluded = computed(() => {
  const scope = board.scope.value
  return [
    { label: '由其他软件管理', items: scope.notWrittenByUs },
    { label: '当前未启用', items: scope.notActive },
    { label: '当前状态未知', items: scope.notRead },
    { label: '不支持还原', items: scope.noRemovalPath },
  ].filter((group) => group.items.length)
})
function askRestore(row?: BoardRow) {
  if (busy.value) return
  pending.value = row ?? null
  confirmRestore.value?.showModal()
}
async function confirm() {
  if (busy.value || !confirmRestore.value?.open) return
  const row = pending.value
  confirmRestore.value.close()
  if (row) await onRemove(row)
  else await onRestoreAll()
}

onMounted(() => {
  void board.refresh()
})

// 仅在切档结束或接收 Fn 热键后更新明细。首次进入页面的档位同步无需再查一次。
function refreshMode() {
  if (board.removing.value) return // 批量还原结束时统一重读
  if (confirmRestore.value?.open) confirmRestore.value.close()
  void board.refresh(true)
}
watch(
  () => mode.syncing,
  (syncing) => {
    if (!syncing) refreshMode()
  },
)
mode.$onAction(({ name, after }) => {
  if (name === 'applyHotkeyMirror' && !mode.syncing) after(refreshMode)
})

async function onRemove(row: BoardRow) {
  const confirmed = await board.removeOne(row.item)
  const entry = board.removalLog.value.find((e) => e.id === row.item.id)
  const text = entry?.message ?? '已发送还原命令'
  if (!confirmed) Message.error(`${row.item.name}：${text}`)
  else if (entry?.ok) Message.success(`${row.item.name}：${text}`)
  else Message.warning(`${row.item.name}：${text}`)
}

async function onRestoreAll() {
  const result = await board.restoreAll()
  if (result.total === 0) {
    Message.info('当前没有可还原的项')
    return
  }
  const parts = [`已确认还原 ${result.confirmed} 项`]
  if (result.unconfirmed > 0) parts.push(`${result.unconfirmed} 项已发送命令，结果未确认`)
  if (result.failed > 0) parts.push(`${result.failed} 项还原未确认`)
  const text = parts.join(' · ')
  if (result.failed > 0) Message.error(text)
  else if (result.unconfirmed > 0) Message.warning(text)
  else Message.success(text)
}
</script>

<template>
  <section class="board-panel panel-card">
    <header class="board-head" @focusin="showTable = true">
      <div class="head-main">
        <h2 class="section-label"><ListChecks aria-hidden="true" />功能明细与还原</h2>
        <span role="status" class="control-note">{{
          board.loading.value
            ? '正在读取…'
            : board.removing.value
              ? '正在还原…'
              : `共 ${board.summary.value.total} 项`
        }}</span>
      </div>
      <div class="head-actions">
        <button
          type="button"
          class="btn-ghost btn-refresh"
          :disabled="busy"
          @click="board.refresh()"
        >
          <RefreshCw :size="16" />重新读取
        </button>
        <button
          type="button"
          class="btn-apply btn-restore"
          :disabled="busy || !board.restorePlan.value.length"
          @click="askRestore()"
        >
          <RotateCcw :size="17" />批量还原（{{ board.restorePlan.value.length }} 项）
        </button>
        <button
          type="button"
          class="btn-ghost"
          title="返回概览顶部"
          aria-label="返回概览顶部"
          @click="$emit('back')"
        >
          <ArrowUp :size="18" />
        </button>
      </div>
      <div class="toolbar">
        <div role="group" aria-label="功能分类" class="filters">
          <button
            v-for="category in categories"
            :key="category.id"
            type="button"
            :aria-pressed="selectedGroup === category.id"
            @click="selectedGroup = category.id"
          >
            {{ category.label }}
          </button>
        </div>
        <label
          ><input v-model="needsAttention" type="checkbox" />只看需核对项（{{
            attentionCount
          }}）</label
        >
        <label><input v-model="technical" type="checkbox" />技术详情</label>
      </div>
    </header>
    <div ref="tableArea" class="board-scroll">
      <table v-if="showTable && groups.length" class="board-table" aria-label="设置与实测对比">
        <thead>
          <tr>
            <th scope="col">功能</th>
            <th scope="col">设置值</th>
            <th scope="col">实测值</th>
            <th scope="col">状态</th>
            <th scope="col">操作</th>
          </tr>
        </thead>
        <tbody v-for="group in groups" :key="group.id">
          <tr v-if="!selectedGroup" class="group-row">
            <th colspan="5" scope="rowgroup">
              {{ group.label }}<span>{{ group.rows.length }} 项</span>
            </th>
          </tr>
          <tr
            v-for="row in group.rows"
            :key="row.item.id"
            data-testid="applied-feature-row"
            :class="['feature-row', row.verdict.status]"
          >
            <td>
              <span class="name">{{ row.item.name }}</span>
              <span v-if="technical" class="note">{{ featureNote(row.item, row.verdict) }}</span>
            </td>
            <td>
              {{ featureValue(row.item.id, board.intents.value[row.item.id]?.value) }}
              <code v-if="technical && row.item.intentPath">{{ row.verdict.intentText }}</code>
            </td>
            <td>
              {{ readValue(row.item) }}
              <span v-if="row.verdict.inferred" class="note">推断值</span>
              <code v-if="technical && row.item.readback">{{ row.verdict.observedText }}</code>
            </td>
            <td>
              <span class="status">{{ row.verdict.statusLabel }}</span>
            </td>
            <td>
              <button
                v-if="row.verdict.canRemove"
                type="button"
                class="btn-remove"
                :disabled="busy"
                :aria-label="'还原' + row.item.name"
                :title="
                  row.item.removalConfirm === 'readback'
                    ? '还原后重新读取，确认结果'
                    : '只能确认命令是否被接受'
                "
                @click="askRestore(row)"
              >
                还原
              </button>
              <span v-else class="blocked">无法还原</span>
            </td>
          </tr>
        </tbody>
      </table>
      <p v-else-if="showTable" class="empty control-note">当前分类没有需要核对的设置。</p>
    </div>
    <div v-if="board.removalLog.value.length" class="board-result">
      <h3>最近还原结果</h3>
      <div v-for="entry in board.removalLog.value" :key="entry.id" :class="{ ok: entry.ok }">
        <strong>{{ entry.name }}</strong> {{ entry.message }}
      </div>
      <details>
        <summary>查看上次操作步骤</summary>
        <CompositeSteps
          :steps="board.composite.state.value.steps"
          :partial="board.composite.state.value.partialApplied"
          :message="board.composite.state.value.message"
        />
      </details>
    </div>
    <dialog ref="confirmRestore" aria-labelledby="restore-title" @close="pending = null">
      <h2 id="restore-title" class="section-label">
        {{
          pending
            ? '还原「' + pending.item.name + '」？'
            : '还原全部 ' + board.restorePlan.value.length + ' 项设置？'
        }}
      </h2>
      <div data-testid="restore-scope">
        <p v-if="!pending">将按以下清单还原，页面筛选不会缩小还原范围。</p>
        <ul>
          <li v-for="item in affected" :key="item.id">
            <strong>{{ item.name }}</strong>
            <span>{{ item.removal.map((step) => step.label).join('、') }}</span>
            <span v-if="board.observed.value[item.id]?.state !== 'ok'" class="warn"
              >当前状态未确认</span
            >
          </li>
        </ul>
        <details v-if="!pending">
          <summary>查看跳过的项目和原因</summary>
          <p v-for="group in excluded" :key="group.label">
            <strong>{{ group.label }}</strong> {{ group.items.join('、') }}
          </p>
        </details>
      </div>
      <p class="control-note">还原后会重新读取状态。部分操作失败时，已完成的更改会保留。</p>
      <div class="confirm-actions">
        <button
          type="button"
          class="btn-ghost cancel-restore"
          autofocus
          @click="confirmRestore?.close()"
        >
          取消
        </button>
        <button
          type="button"
          class="btn-apply confirm-restore"
          :disabled="busy || !affected.length"
          @click="confirm"
        >
          确认还原
        </button>
      </div>
    </dialog>
  </section>
</template>

<style scoped lang="scss">
.board-panel {
  min-height: calc(100cqh - 45px);
  padding: var(--panel-padding);
}
.head-main,
.head-actions,
.toolbar,
.filters,
.toolbar label,
.head-actions button,
.board-head {
  display: flex;
  align-items: center;
  gap: 10px;
}
.board-head,
.toolbar {
  justify-content: space-between;
  flex-wrap: wrap;
}
.head-main .section-label {
  display: flex;
  align-items: center;
  gap: 10px;
  margin: 0;
  font-size: 20px;
}
.head-main svg {
  color: var(--accent);
}
.toolbar {
  width: 100%;
  margin-block: 8px;
}
.filters {
  background: var(--bg-inset);
  border-radius: var(--radius-lg);
  border: 1px solid var(--hair);
  gap: 2px;
  padding: 3px;
  margin-right: auto;
}
.filters button {
  padding: 7px clamp(10px, 1.5vw, 24px);
  font-size: 15px;
  font-weight: 600;
  cursor: pointer;
  border-radius: var(--radius-md);
}
.filters button:hover {
  background: var(--color-overlay-strong);
}
.filters button[aria-pressed='true'] {
  color: white;
  background: var(--action-blue);
}
.toolbar label {
  cursor: pointer;
  color: var(--muted);
  font-size: 14px;
  gap: 7px;
  padding: 6px;
}
input {
  width: 16px;
  height: 16px;
  accent-color: var(--action-blue);
}
.board-scroll {
  min-height: 200px;
}
.board-table {
  table-layout: fixed;
  border-spacing: 0;
  border-collapse: separate;
  width: 100%;
  font-size: 15px;
  font-variant-numeric: tabular-nums;
}
th,
td {
  padding: 10px 16px;
  text-align: left;
  overflow-wrap: anywhere;
  border-bottom: 1px solid var(--hair);
  height: 49px;
}
thead th {
  background: var(--bg-inset);
  color: var(--muted);
  font-size: 14px;
  position: sticky;
  top: 0;
  z-index: 1;
}
thead th:first-child {
  width: 30%;
  border-radius: 8px 0 0 0;
}
thead th:nth-child(4) {
  width: 22%;
}
thead th:last-child {
  width: 15%;
  border-radius: 0 8px 0 0;
}
thead th:last-child,
td:last-child {
  text-align: right;
}
.group-row th {
  font-weight: 700;
  font-size: 16px;
  color: var(--accent);
  padding-top: 16px;
}
.group-row span {
  font-size: 13px;
  font-weight: 400;
  color: var(--weak);
  margin-left: 10px;
}
.name {
  font-weight: 600;
}
.note,
code {
  display: block;
  white-space: normal;
  color: var(--muted);
  font-size: 13px;
  line-height: 1.5;
  margin-top: 5px;
  user-select: text;
}
.status,
.blocked {
  font-size: 14px;
  color: var(--weak);
}
.status::before {
  content: '';
  display: inline-block;
  width: 7px;
  height: 7px;
  background: currentColor;
  border-radius: 50%;
  margin-right: 8px;
}
.match .status,
.ok {
  color: var(--color-accent-green);
}
.mismatch,
.hardware-only,
.read-failed,
.intent-missing {
  background: var(--temp-hot-bg);
}
.mismatch .status,
.hardware-only .status,
.intent-missing .status,
.warn {
  color: var(--temp-hot);
}
.read-failed .status {
  color: var(--temp-critical);
}
.btn-remove {
  padding: 5px 16px;
  border: 1px solid var(--hair-strong);
  border-radius: 6px;
  cursor: pointer;
  color: var(--accent);
  font-weight: 600;
  font-size: 14px;
  background: var(--bg-panel);
}
.btn-remove:hover {
  background: var(--accent-dim);
}
.btn-remove:disabled {
  opacity: 0.6;
  cursor: wait;
}
.empty {
  text-align: center;
  padding: 60px 0;
}
.board-result {
  margin-top: 20px;
  line-height: 1.8;
}
.board-result strong {
  margin-right: 8px;
}
.board-result h3 {
  font-size: 17px;
}
summary {
  cursor: pointer;
  color: var(--accent);
  padding: 8px 0;
}
dialog {
  margin: auto;
  width: min(540px, 90vw);
  max-height: 84vh;
  color: var(--ink);
  background: var(--bg-raised);
  border: 1px solid var(--hair);
  border-radius: 12px;
  box-shadow: 0 10px 42px var(--color-shadow-pop);
  padding: 24px;
  font-size: 15px;
  line-height: 1.6;
}
dialog::backdrop {
  background: #0d132056;
}
dialog li {
  margin: 12px 0;
}
dialog li span {
  display: block;
  font-size: 14px;
  color: var(--muted);
}
dialog details p {
  margin-bottom: 6px;
}
.confirm-actions {
  display: flex;
  justify-content: flex-end;
  gap: 12px;
  margin-top: 18px;
}
@media (max-width: 900px) {
  th,
  td {
    padding: 8px;
  }
  .board-table {
    font-size: 14px;
  }
}
</style>
