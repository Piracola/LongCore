import { computed, nextTick, onMounted, onUnmounted, reactive, ref, watch } from 'vue'
import { Message } from '@arco-design/web-vue'
import { AutoFanControl, Fan } from '@/utils/bridge'
import { useConfigStore } from '@/stores/config'
import { useActivityStore } from '@/stores/activity'
import { useFanStore } from '@/stores/fan'
import { useCompositeWrite } from '@/composables/useCompositeWrite'
import { FAN_MAX_RPM, FAN_MIN_RPM } from '@/constants'

export interface FanCurvePoint {
  temp: number
  speed: number
}

/**
 * 风扇曲线编辑器逻辑: 节点数据/坐标映射/拖拽与右键菜单/编辑弹窗/自动保存/服务开关.
 * 模板所需的全部状态与动作由此统一暴露, 组件只负责渲染.
 */
export function useFanCurveEditor() {
  const configStore = useConfigStore()
  const activity = useActivityStore()
  const fanStore = useFanStore()
  const composite = useCompositeWrite()

  const activeTab = ref<'CPU' | 'GPU'>('CPU')
  // 出厂默认曲线（与后端 JiaoLongConfig.FanSection 保持一致）。
  // 两处用途: ① 挂载前的占位值(避免"打开页面先跳一下"); ②「恢复默认」按钮的目标值。
  // 数值改动必须同步 JiaoLongConfig.FanSection —— AGENTS.md 风扇控制边界红线。
  const DEFAULT_CPU_CURVE: FanCurvePoint[] = [
    { temp: 60, speed: 1500 },
    { temp: 65, speed: 1800 },
    { temp: 70, speed: 2800 },
    { temp: 75, speed: 3200 },
    { temp: 80, speed: 3500 },
    { temp: 85, speed: 3600 },
    { temp: 90, speed: 4500 },
    { temp: 95, speed: 5800 },
  ]

  const DEFAULT_GPU_CURVE: FanCurvePoint[] = [
    { temp: 60, speed: 1500 },
    { temp: 65, speed: 2000 },
    { temp: 70, speed: 2800 },
    { temp: 75, speed: 3000 },
    { temp: 80, speed: 3600 },
    { temp: 84, speed: 5000 },
    { temp: 87, speed: 5800 },
  ]

  const cpuPoints = ref<FanCurvePoint[]>(DEFAULT_CPU_CURVE.map((p) => ({ ...p })))
  const gpuPoints = ref<FanCurvePoint[]>(DEFAULT_GPU_CURVE.map((p) => ({ ...p })))
  const currentPoints = computed(() =>
    activeTab.value === 'CPU' ? cpuPoints.value : gpuPoints.value,
  )
  // 旧配置可能含默认温区以外的节点。载入时扩展一次坐标轴，拖动时保持坐标系稳定。
  function tempRange(points: FanCurvePoint[], defaults: FanCurvePoint[]) {
    const temperatures = [...defaults, ...points].map((p) => p.temp)
    return [Math.min(...temperatures), Math.max(...temperatures)]
  }
  const tempRanges = reactive({
    CPU: tempRange([], DEFAULT_CPU_CURVE),
    GPU: tempRange([], DEFAULT_GPU_CURVE),
  })
  const currentTempRange = computed(() => tempRanges[activeTab.value])
  const curvesReady = ref(false)

  // 纵轴上限对齐硬件真实上限 5800: 驱动侧 FanSpeedRawMax(Blding64)=58 会拒绝更高值,
  // 允许拖到 6800 只会得到一个永远不会被下发、还会被 ConfigRange 收敛的假值。
  const speedRange = [FAN_MIN_RPM, FAN_MAX_RPM]
  const padding = { top: 40, right: 60, bottom: 40, left: 60 }

  const containerRef = ref<HTMLDivElement | null>(null)
  const width = ref(0)
  const height = ref(0)
  let resizeObserver: ResizeObserver | null = null

  const draggingIndex = ref<number | null>(null)
  const menuVisible = ref(false)
  const menuPos = reactive({ x: 0, y: 0 })
  const selectedIndex = ref<number | null>(null)
  const showEdit = ref(false)
  const editForm = reactive({ temp: 0, speed: 0 })
  // 曲线服务运行状态：镜像 fanStore 的常驻四态读数（null = 读不到，不得当 false 用）
  const isServiceRunning = computed(() =>
    fanStore.curveService.state === 'ok' ? fanStore.curveService.value : null,
  )
  const serviceLoading = ref(false)
  const saveState = ref<'idle' | 'saving' | 'saved' | 'error'>('idle')
  const lastSavedAt = ref<number | null>(null)

  let autoSaveTimer: number | null = null

  const canDelete = computed(() => selectedIndex.value !== null && currentPoints.value.length > 2)

  const isValidRender = computed(() => {
    return (
      curvesReady.value &&
      width.value > 0 &&
      height.value > 0 &&
      currentPoints.value.every((p) => !isNaN(p.temp) && !isNaN(p.speed))
    )
  })

  function onTabChange() {
    closeMenu()
    draggingIndex.value = null
    selectedIndex.value = null
  }

  const checkServiceStatus = async () => {
    // 曲线服务状态由 App.vue 常驻轮询维护（fanStore.curveService），这里只借用，
    // 不再自立一套 —— 否则切页回来读数会假死，且多一路查询打扰 EC。
    await fanStore.refreshCurveService()
  }

  /**
   * 把「要应用内曲线」这个用户意图落盘, 供 SelfStart 在下次开机时遵循。
   * 没有这一步, BootAdvancedFanControlSystem 会在每次开机把用户刚关掉的接管重新拉起。
   * 落盘失败不阻断本地的启停结果 —— 本地状态才是用户当下看到的真相。
   * 只用于**开启**方向：关闭方向由交还 EC 三步里的落盘步骤负责（那一步失败必须报出来）。
   */
  const persistServiceIntent = async (enabled: boolean) => {
    try {
      if (!configStore.config) return
      configStore.config.Fan.Enabled = enabled
      await configStore.saveConfig()
    } catch (e) {
      console.error('风扇曲线接管意图保存失败:', e)
    }
  }

  const handleServiceToggle = async (newValue: string | number | boolean): Promise<boolean> => {
    serviceLoading.value = true
    try {
      if (newValue) {
        const result = await AutoFanControl.Start()
        if (!result.Success) throw new Error(result.Message || '自动风扇控制启用失败')
        await persistServiceIntent(true)
      } else {
        // 关掉曲线开关**就是**交还 EC（README「与 EC 固件的关系」/ KNOWN_ISSUES 第 5 条
        // 的口径）：只停服务 + 落盘是假交还 —— 0xB20 手动掩码还置位、EC 温控仍被绕开。
        // 与看板 fan.curve 的「移除」、本页「交还 EC 固件温控」共用同一组三步（顺序即语义）。
        if (!(await runHandoffToEcSteps())) {
          throw new Error(composite.state.value.message || '交还 EC 未完成，曲线开关未关闭')
        }
      }
      await fanStore.refreshCurveService()
      const matches = isServiceRunning.value === !!newValue
      if (matches) Message.success(newValue ? '应用内曲线已启用' : '已交还 EC 温控')
      else Message.warning('已发送命令，风扇控制状态未确认')
      activity.record({
        source: 'user',
        intent: newValue ? '启用风扇曲线控制' : '停止风扇曲线控制',
        requestedValue: !!newValue,
        outcome: matches ? 'applied' : 'accepted',
        reversible: 'c',
      })
      return matches
    } catch (error) {
      Message.error(error instanceof Error ? error.message : '操作失败，请检查日志')
      await fanStore.refreshCurveService().catch(() => undefined)
      activity.record({
        source: 'user',
        intent: newValue ? '启用风扇曲线控制' : '停止风扇曲线控制',
        requestedValue: !!newValue,
        outcome: 'failed',
        reversible: 'c',
      })
      return false
    } finally {
      serviceLoading.value = false
    }
  }
  const autoSave = async () => {
    saveState.value = 'saving'
    const fan = configStore.config?.Fan
    const previousCpu = fan?.CpuFanCurve
    const previousGpu = fan?.GpuFanCurve
    try {
      if (!fan) throw new Error('未读取风扇设置')
      fan.CpuFanCurve = cpuPoints.value.map((p) => ({ ...p }))
      fan.GpuFanCurve = gpuPoints.value.map((p) => ({ ...p }))
      const submitted = fan.CpuFanCurve
      try {
        const result = await configStore.saveConfig()
        if (!result?.Success) throw new Error(result?.Message || '曲线保存失败')
      } catch (err) {
        // 只撤回当前提交，保留其他页面同时修改的设置。
        if (fan.CpuFanCurve === submitted && previousCpu && previousGpu) {
          fan.CpuFanCurve = previousCpu
          fan.GpuFanCurve = previousGpu
        }
        throw err
      }
      if (fan.CpuFanCurve === submitted && autoSaveTimer === null) {
        lastSavedAt.value = Date.now()
        saveState.value = 'saved'
      }
    } catch (e) {
      saveState.value = 'error'
      Message.error('风扇曲线未保存，请重新打开风扇曲线页核对设置。')
      console.error('Save failed:', e)
    }
  }
  watch(
    [cpuPoints, gpuPoints],
    () => {
      if (!curvesReady.value) return // 打开页面加载存档时不能触发保存。
      if (autoSaveTimer) {
        clearTimeout(autoSaveTimer)
      }
      saveState.value = 'saving'
      autoSaveTimer = window.setTimeout(() => {
        autoSaveTimer = null
        void autoSave()
      }, 500)
    },
    { deep: true },
  )

  /**
   * 「恢复默认」—— 曲线页所辖设置的出厂值复位。
   *
   * 边界（AGENTS.md 风扇控制边界）:
   * - 只复位 CPU/GPU 两条曲线。Fan.Enabled 绝不碰: 关掉它会停曲线服务交还 EC,
   *   那是「交还 EC 固件温控」按钮的职责, 不是恢复默认的副作用。
   * - 时间常数/合并开关/噪音档位不属本页(它们在设置页 FanBehavior), 不动。
   * - 走既有 autoSave 存盘路径; FanConfigFingerprint 保证存盘后当拍生效, 无需重启。
   * - 恢复的是"出厂曲线", 不必等保存结果才更新图面 —— 深度 watch 会触发自动保存,
   *   保存失败时 saveState 会亮「保存失败」, 用户能看到。
   */
  const resetToDefaults = () => {
    tempRanges.CPU = tempRange([], DEFAULT_CPU_CURVE)
    tempRanges.GPU = tempRange([], DEFAULT_GPU_CURVE)
    cpuPoints.value = DEFAULT_CPU_CURVE.map((p) => ({ ...p }))
    gpuPoints.value = DEFAULT_GPU_CURVE.map((p) => ({ ...p }))
    Message.info('两条曲线已恢复出厂默认，正在保存')
  }

  function safeMapX(val: number): number {
    if (isNaN(val) || width.value <= 0) return 0
    const result = mapX(val)
    return isNaN(result) ? 0 : result
  }

  function safeMapY(val: number): number {
    if (isNaN(val) || height.value <= 0) return 0
    const result = mapY(val)
    return isNaN(result) ? 0 : result
  }

  function mapX(temp: number) {
    const innerWidth = width.value - padding.left - padding.right
    const range = currentTempRange.value
    const ratio = (temp - range[0]!) / (range[1]! - range[0]!)
    return padding.left + ratio * innerWidth
  }

  function mapY(speed: number) {
    const innerHeight = height.value - padding.top - padding.bottom
    const ratio = (speed - speedRange[0]!) / (speedRange[1]! - speedRange[0]!)
    return padding.top + (1 - ratio) * innerHeight
  }

  function unmapX(x: number) {
    const innerWidth = width.value - padding.left - padding.right
    const range = currentTempRange.value
    const ratio = (x - padding.left) / innerWidth
    return range[0]! + ratio * (range[1]! - range[0]!)
  }

  function unmapY(y: number) {
    const innerHeight = height.value - padding.top - padding.bottom
    const ratio = (y - padding.top) / innerHeight
    return speedRange[0]! + (1 - ratio) * (speedRange[1]! - speedRange[0]!)
  }

  const polylinePoints = computed(() => {
    return currentPoints.value.map((p) => `${safeMapX(p.temp)},${safeMapY(p.speed)}`).join(' ')
  })

  // 计算面积渐变闭合多边形的坐标点
  const polygonPoints = computed(() => {
    if (currentPoints.value.length === 0) return ''
    const pts = currentPoints.value.map((p) => `${safeMapX(p.temp)},${safeMapY(p.speed)}`)
    // 投影右下角点与左下角点以闭合底部
    const lastPt = currentPoints.value[currentPoints.value.length - 1]
    const firstPt = currentPoints.value[0]
    pts.push(`${safeMapX(lastPt!.temp)},${safeMapY(speedRange[0]!)}`)
    pts.push(`${safeMapX(firstPt!.temp)},${safeMapY(speedRange[0]!)}`)
    return pts.join(' ')
  })

  function parseConfigPoints(rawData: unknown): FanCurvePoint[] | null {
    if (!rawData || !Array.isArray(rawData)) return null
    const cleanData = rawData.map((item) => {
      const rec = (item ?? {}) as Record<string, unknown>
      const t = Number(rec.temp ?? rec.Temp ?? rec.Temperature ?? rec.temperature ?? 0)
      const s = Number(rec.speed ?? rec.Speed ?? rec.FanSpeed ?? rec.rpm ?? 0)
      return { temp: t, speed: s }
    })
    const validData = cleanData.filter(
      (p: FanCurvePoint) => Number.isFinite(p.temp) && Number.isFinite(p.speed) && p.temp > 0,
    )
    return validData.length > 0 ? validData : null
  }

  onMounted(async () => {
    // 先挂监听再读状态：启动时自动应用的完成通知可能在两次 await 之间到达。
    window.addEventListener('noise-ceiling-changed', refreshCeilingState)
    if (containerRef.value) {
      resizeObserver = new ResizeObserver((entries) => {
        const entry = entries[0]
        if (entry!.contentRect.width > 0 && entry!.contentRect.height > 0) {
          width.value = entry!.contentRect.width
          height.value = entry!.contentRect.height
        }
      })
      resizeObserver.observe(containerRef.value)
    }

    void checkServiceStatus()
    void refreshCeilingState()
    try {
      if (!configStore.config) {
        await configStore.fetchConfig()
      }
      const advancedConfig = configStore.config?.Fan
      if (!advancedConfig) {
        saveState.value = 'error'
        return
      }
      const parsedCpu = parseConfigPoints(advancedConfig?.CpuFanCurve)
      if (parsedCpu) cpuPoints.value = parsedCpu
      const parsedGpu = parseConfigPoints(advancedConfig?.GpuFanCurve)
      if (parsedGpu) gpuPoints.value = parsedGpu
      tempRanges.CPU = tempRange(cpuPoints.value, DEFAULT_CPU_CURVE)
      tempRanges.GPU = tempRange(gpuPoints.value, DEFAULT_GPU_CURVE)
      await nextTick()
      curvesReady.value = true
    } catch (e) {
      saveState.value = 'error'
      console.error(e)
    }
  })

  onUnmounted(() => {
    resizeObserver?.disconnect()
    window.removeEventListener('noise-ceiling-changed', refreshCeilingState)
    if (autoSaveTimer !== null) {
      clearTimeout(autoSaveTimer)
      void autoSave() // 编辑后立即切页也要保存最后一次修改。
    }
  })

  function onDragStart(index: number, e: MouseEvent) {
    if (e.button !== 0) return
    draggingIndex.value = index
    menuVisible.value = false
  }

  function onSvgMouseMove(e: MouseEvent) {
    if (draggingIndex.value === null) return

    const rect = containerRef.value!.getBoundingClientRect()
    const mouseX = e.clientX - rect.left
    const mouseY = e.clientY - rect.top

    let newTemp = Math.round(unmapX(mouseX))
    let newSpeed = Math.round(unmapY(mouseY))

    newSpeed = Math.max(speedRange[0]!, Math.min(newSpeed, speedRange[1]!))

    const idx = draggingIndex.value
    const pointsRef = currentPoints.value
    const range = currentTempRange.value

    const minT = idx === 0 ? range[0] : pointsRef[idx - 1]!.temp + 1
    const maxT = idx === pointsRef.length - 1 ? range[1] : pointsRef[idx + 1]!.temp - 1
    newTemp = Math.max(minT!, Math.min(newTemp, maxT!))

    pointsRef[idx]!.temp = newTemp
    pointsRef[idx]!.speed = newSpeed
  }

  function onDragEnd() {
    draggingIndex.value = null
  }

  const menuStyle = computed(() => ({
    left: `${menuPos.x}px`,
    top: `${menuPos.y}px`,
    // 从点击点左上角生长(popover origin-aware)
    transformOrigin: 'top left',
  }))

  function openContextMenu(index: number, e: MouseEvent) {
    selectedIndex.value = index
    menuVisible.value = true

    const rect = containerRef.value!.getBoundingClientRect()
    menuPos.x = Math.max(0, Math.min(e.clientX - rect.left + 10, rect.width - 160))
    menuPos.y = Math.max(0, Math.min(e.clientY - rect.top, rect.height - 144))
  }

  function closeMenu() {
    menuVisible.value = false
  }

  function getMinTemp(index: number) {
    if (index === 0) return currentTempRange.value[0]
    return currentPoints.value[index - 1]!.temp + 1
  }

  function getMaxTemp(index: number) {
    if (index === currentPoints.value.length - 1) return currentTempRange.value[1]
    return currentPoints.value[index + 1]!.temp - 1
  }

  function onAddNode() {
    if (selectedIndex.value === null) return
    const pointsRef = currentPoints.value
    const curr = pointsRef[selectedIndex.value]
    const next = pointsRef[selectedIndex.value + 1]

    if (curr == undefined) return
    if (!next || next.temp <= curr.temp + 1) return

    pointsRef.splice(selectedIndex.value + 1, 0, {
      temp: Math.floor((curr.temp + next.temp) / 2),
      speed: Math.floor((curr.speed + next.speed) / 2),
    })
    closeMenu()
  }

  function onRemoveNode() {
    if (!canDelete.value || selectedIndex.value === null) return
    currentPoints.value.splice(selectedIndex.value, 1)
    closeMenu()
    selectedIndex.value = null
  }

  function openEditModal() {
    if (selectedIndex.value === null) return
    const p = currentPoints.value[selectedIndex.value]
    editForm.temp = p!.temp
    editForm.speed = p!.speed
    showEdit.value = true
    closeMenu()
  }

  function onEditConfirm() {
    const index = selectedIndex.value
    if (index === null) return false
    const { temp, speed } = editForm
    if (!Number.isInteger(temp) || temp < getMinTemp(index)! || temp > getMaxTemp(index)!) {
      Message.warning(`请输入 ${getMinTemp(index)} 到 ${getMaxTemp(index)} °C 之间的整数温度`)
      return false
    }
    if (!Number.isInteger(speed) || speed < FAN_MIN_RPM || speed > FAN_MAX_RPM) {
      Message.warning(`请输入 ${FAN_MIN_RPM} 到 ${FAN_MAX_RPM} RPM 之间的整数转速`)
      return false
    }
    currentPoints.value[index] = { temp, speed }
    showEdit.value = false
    return true
  }

  /**
   * 停曲线服务，并用**独立回读**确认「真的停了」（v4 §8.4：命令被接受 ≠ 已生效）。
   *
   * 两个方向都不能偷懒：
   * - 只看 Stop() 的返回值会假红：命令报失败 ≠ 没生效（后端曾在真停成功时返回 false），
   *   而这里一判失败就会中止后面的撤掩码/落盘，交还 EC 整条路断掉（安全问题）。
   * - 不看返回值直接往下走会假绿：没确认停掉就去撤掩码，曲线下一拍又把掩码写回来。
   *
   * FIX-D（2026-10-06）：**不再**先自读一次"服务在不在跑"来决定发不发 Stop。那是 TOCTOU ——
   * 并发的 Start（开机自启 / 另一个页面）刚把曲线拉起来时，自读到的"没在跑"会让 Stop 被跳过，
   * 于是下一步 `Fan.RemoveFanSpeed` 撤掉的 0xB20 掩码立刻被曲线下一拍写回来。
   * `Stop()` 现在幂等（没在跑也返回 Success=true），这个短路没有存在理由。
   *
   * 回读契约（v4 §14.11，2026-10-06 起）：`AutoFanControl.IsRunning()` 恒 Success=true，
   * 运行态在 Data。读到 Success !== true 说明这次读本身失败（或契约又被写反）——
   * 此时 Data 一律不采信，按"未确认已停止"中止，绝不当作"没在跑"。
   */
  async function stopCurveService(): Promise<{ stopped: boolean; message: string }> {
    const stop = await AutoFanControl.Stop()
    if (stop.Success === true) return { stopped: true, message: stop.Message }

    let observed: unknown
    try {
      const read = await AutoFanControl.IsRunning()
      observed = read.Success === true ? read.Data : undefined
    } catch (err) {
      return {
        stopped: false,
        message: `${stop.Message}；回读异常，未确认已停止：${err instanceof Error ? err.message : '未知错误'}`,
      }
    }
    if (observed === false) {
      return { stopped: true, message: `${stop.Message}；独立回读确认已停止` }
    }
    return {
      stopped: false,
      message:
        observed === true
          ? `${stop.Message}；独立回读确认仍在运行`
          : `${stop.Message}；回读无数据，未确认已停止`,
    }
  }

  /**
   * 交还 EC 固件温控的三步（顺序即语义，与看板注册表 fan.curve.removal 同一口径）：
   * 停曲线服务 → `Fan.RemoveFanSpeed`（撤 0xB20 手动掩码）→ `Fan.Enabled=false` 落盘。
   *
   * 三个入口共用它，避免任何一处少发一步：
   * 曲线页「交还 EC 固件温控」、曲线开关关掉（handleServiceToggle(false)）、
   * 概览页看板 fan.curve 的「移除」。
   *
   * @returns true = 三步都生效
   */
  async function runHandoffToEcSteps(): Promise<boolean> {
    const event = await composite.run({
      source: 'user',
      transport: 'ec',
      requestedValue: null,
      reversible: 'c',
      compensation: '交还 EC 固件温控',
      preRead: {
        value: fanStore.curveService.value,
        readable: fanStore.curveService.state === 'ok',
      },
      steps: [
        {
          label: '停止应用内曲线服务',
          transport: 'ec',
          requestedValue: false,
          run: async () => {
            // 现读而不是拿 5s 轮询的镜像：刚起来的服务会被漏掉，
            // 那样下一步的 RemoveFanSpeed 立刻被曲线写回。
            const stopped = await stopCurveService()
            return { accepted: stopped.stopped, message: stopped.message }
          },
        },
        {
          label: '解除手动转速限制，恢复 EC 温控',
          transport: 'ec',
          requestedValue: null,
          run: async () => {
            const remove = await Fan.RemoveFanSpeed()
            return { accepted: remove.Success === true, message: remove.Message }
          },
        },
        {
          label: '关闭曲线自动启动并保存',
          transport: 'config',
          requestedValue: false,
          run: async () => {
            if (!configStore.config) return { accepted: false, message: '设置未加载，无法保存' }
            configStore.config.Fan.Enabled = false
            const res = (await configStore.saveConfig()) as
              { Success?: boolean; Message?: string } | undefined
            return { accepted: res?.Success === true, message: res?.Message ?? '配置保存失败' }
          },
        },
        {
          // 放在三步之后: 封顶启用时 Fan.Enabled 一定是 true(后端 UpdateFanCeiling 写的)。
          // 漏掉这一步, 交还完就会留下"Fan.Enabled=false 但 CeilingEnabled=true"的矛盾配置,
          // 下次开机 SelfStart 会按封顶把曲线重新拉起来 —— 用户以为交还了, 实际又被接管。
          label: '关闭噪音封顶并解除降频限制',
          transport: 'wmi',
          requestedValue: false,
          skippable: () => !ceilingEnabled.value,
          run: async () => {
            const res = await AutoFanControl.SetNoiseCeiling(
              false,
              ceilingRpm.value,
              ceilingTemp.value,
            )
            return { accepted: res.Success === true, message: res.Message }
          },
        },
      ],
    })

    // 后端在主动交还时会同时收回噪音封顶和它的启动自动应用意愿；前端这份快照
    // 是在下发前拉取的，结束后必须重读，否则两个开关会继续显示旧的“开着”。
    await configStore.refresh().catch(() => undefined)
    await refreshCeilingState()
    return !event.steps.some((s) => s.status === 'failed')
  }

  /**
   * 「交还 EC 固件温控」—— 曲线页的那个按钮。
   *
   * 三步都必须真发出去，缺一不可：
   * 1. 停曲线服务（否则 RemoveFanSpeed 下一拍就被曲线写回去）
   * 2. Fan.RemoveFanSpeed —— 撤掉 0xB20 手动掩码，EC 固件温控重新生效
   * 3. Fan.Enabled = false **并保存**：只改前端内存的话，下次开机 SelfStart 会按
   *    BootAdvancedFanControlSystem 把曲线重新拉起，用户以为交还了、实际没有。
   *
   * 逐项结果与「失败不报成功」沿用 useCompositeWrite 的既有口径（遇失败中止、
   * 已生效项不撤销、partialApplied 显式暴露），不另起一套。
   */
  async function handleHandoffToEc(): Promise<boolean> {
    const ok = await runHandoffToEcSteps()

    if (!ok) {
      // 不得报成功：部分应用时也要让用户看见「哪一步没有生效」
      Message.error(`交还 EC 未完成：${composite.state.value.message ?? '有步骤失败'}`)
    } else {
      Message.success('已交还 EC 固件温控')
      fanStore.setCurveService(false)
    }
    activity.record({
      source: 'user',
      intent: '交还 EC 固件温控',
      requestedValue: null,
      outcome: ok ? 'applied' : 'failed',
      reversible: 'c',
    })
    return ok
  }

  // ── 噪音封顶 ────────────────────────────────────────────────────────
  // 界面只表达"要多少", 下发顺序与成败判定全在后端 AutoFanControl.SetNoiseCeiling:
  // 温度墙(降频)必须先落地, 成功了才允许转速上限生效 —— 反过来会留下一个
  // "风扇被压住、降频还没生效"的窗口, 那正是这个功能最危险的形态。
  // 前端在这里只负责调用与显示, 不自己拼步骤, 也不自己写配置:
  // 封顶相关字段由后端落盘, 前端写完必重新拉取(configStore.refresh —— 强制, 见下)。
  const ceilingEnabled = computed(() => configStore.config?.Fan?.CeilingEnabled ?? false)
  const ceilingAutoApply = computed(() => configStore.config?.Fan?.CeilingAutoApplyOnBoot ?? false)
  const ceilingRpm = ref(3500)
  const ceilingTemp = ref(88)
  const ceilingBusy = ref(false)
  const ceilingAutoBusy = ref(false)
  /** 本进程是否真的把 EC 温度墙下发成功; null = 还没读到 */
  const ceilingApplied = ref<boolean | null>(null)
  /** 温度上限可调范围: 与后端 FanSection.CeilingTempWallC 的 ConfigRange + 写入闸门同口径 */
  const ceilingTempRange: [number, number] = [60, 100]

  /** 滑块停下多久才下发。Arco 的 a-slider 没有"松手"事件, 拖动中每走一步都会触发 change */
  const CEILING_APPLY_DEBOUNCE_MS = 400
  let ceilingApplyTimer: number | null = null
  /** 一笔下发还没回来; 期间的新值只记成"稍后再跑一次", 不排队 */
  const ceilingApplyInFlight = ref(false)
  let ceilingApplyPending = false

  onUnmounted(() => {
    if (ceilingApplyTimer !== null) clearTimeout(ceilingApplyTimer)
  })

  /** 有下发在路上或排队中（含 400ms 去抖窗口）。这期间配置回写不得覆盖滑块上的手 */
  const ceilingApplyBusy = () =>
    ceilingApplyTimer !== null || ceilingApplyInFlight.value || ceilingApplyPending

  watch(
    () => configStore.config?.Fan,
    (fan) => {
      if (!fan) return
      // 拖动途中不要用配置快照盖回去: 一次事务 1.2~1.6s, 用户还在拖的时候配置一刷新
      // 滑块就会弹回上一次下发值, 紧接着那次补发又因"值已相等"被跳过 —— 最新值永远发不出去。
      if (ceilingApplyBusy()) return
      ceilingRpm.value = fan.RpmCap
      ceilingTemp.value = fan.CeilingTempWallC
    },
    { immediate: true },
  )

  const refreshCeilingState = async () => {
    try {
      const res = await AutoFanControl.GetNoiseCeiling()
      ceilingApplied.value = res.Success ? !!res.Data?.Applied : null
    } catch {
      ceilingApplied.value = null
    }
  }

  /**
   * 状态提示。三种情况必须分得开, 混成一句"已开启"就是在骗人:
   * 没启用 / 启用了但温度墙没确认下发(降频可能没生效) / 正常生效。
   */
  const ceilingHint = computed(() => {
    if (!ceilingEnabled.value) return '限制两路风扇转速，CPU 达到温度上限时会降频。'
    if (ceilingApplied.value === false) return '温度上限未确认，降频可能未生效。请检查日志。'
    // null = 还没读到。不能落到下面那句事实断言上（v4 §7：读不到必须显式标注）。
    if (ceilingApplied.value === null) return '未读到温度上限，降频是否生效未知。'
    return `已启用转速上限，CPU 达到温度上限时会降频。`
  })

  const ceilingAutoApplyHint = computed(() =>
    ceilingAutoApply.value
      ? '下次启动 LongCore 时恢复封顶。'
      : '下次启动 LongCore 时不自动恢复封顶。',
  )

  function ensureFanConfig(): boolean {
    if (configStore.config?.Fan) return true
    Message.warning('配置尚未加载，请稍后再试')
    return false
  }

  async function handleCeilingToggle(newValue: string | number | boolean): Promise<boolean> {
    if (ceilingAutoBusy.value || ceilingApplyInFlight.value) return false
    if (!ensureFanConfig()) return false
    const enable = !!newValue
    ceilingBusy.value = true
    try {
      const res = await AutoFanControl.SetNoiseCeiling(enable, ceilingRpm.value, ceilingTemp.value)
      if (!res.Success) throw new Error(res.Message || '噪音封顶操作失败')
      // 后端会顺手改写 Fan.Enabled / 三个封顶字段 —— **必须 refresh（强制）**。
      // fetchConfig() 在配置已加载时直接 return，写了等于没写：开关会停在旧的 false 上，
      // 灰着不动，直到别处（曲线自动保存 → config-changed）碰巧把配置重拉一次。
      await configStore.refresh()
      await fanStore.refreshCurveService()
      await refreshCeilingState()
      if (!enable && ceilingAutoApply.value) {
        Message.info('当前噪音封顶已关闭；「启动时自动应用」仍开启，下次启动会恢复')
      } else {
        Message.success(res.Message)
      }
      activity.record({
        source: 'user',
        intent: enable ? '启用噪音封顶' : '关闭噪音封顶',
        requestedValue: enable,
        outcome: 'applied',
        reversible: 'b',
      })
      return true
    } catch (error) {
      Message.error(error instanceof Error ? error.message : '噪音封顶操作失败')
      // 后端可能已经把配置改了一半(关闭时: 转速上限已撤、功耗态没关掉)，重新拉一次，
      // 别让卡片停在"还是开着"的旧状态上 —— 那正是让人分不清到底生效了没有的来源。
      await configStore.refresh().catch(() => undefined)
      await refreshCeilingState()
      activity.record({
        source: 'user',
        intent: enable ? '启用噪音封顶' : '关闭噪音封顶',
        requestedValue: enable,
        outcome: 'failed',
        reversible: 'b',
      })
      return false
    } finally {
      ceilingBusy.value = false
      // 开关在途时被记下的滑块改动，这时补发一次。
      if (ceilingApplyPending) {
        ceilingApplyPending = false
        void applyCeilingValues()
      }
    }
  }

  async function handleCeilingAutoApplyToggle(
    newValue: string | number | boolean,
  ): Promise<boolean> {
    if (ceilingBusy.value || ceilingAutoBusy.value || ceilingApplyInFlight.value) return false
    if (!ensureFanConfig()) return false
    const enable = !!newValue
    ceilingAutoBusy.value = true
    try {
      // 开启自动应用时，把界面上还没落盘的滑块值一起记住。当前封顶正在生效时仍走
      // SetNoiseCeiling 的完整下发，不能用“只写配置”的接口跳过硬件。
      if (enable) {
        if (ceilingApplyTimer !== null) {
          clearTimeout(ceilingApplyTimer)
          ceilingApplyTimer = null
        }
        const fan = configStore.config?.Fan
        if (
          fan &&
          (fan.RpmCap !== ceilingRpm.value || fan.CeilingTempWallC !== ceilingTemp.value)
        ) {
          const res = ceilingEnabled.value
            ? await AutoFanControl.SetNoiseCeiling(true, ceilingRpm.value, ceilingTemp.value)
            : await AutoFanControl.SaveNoiseCeilingProfile(ceilingRpm.value, ceilingTemp.value)
          if (!res.Success) throw new Error(res.Message || '记录噪音封顶参数失败')
          await configStore.refresh()
        }
      }
      const res = await AutoFanControl.SetCeilingAutoApplyOnBoot(enable)
      if (!res.Success) throw new Error(res.Message || '启动时自动应用设置失败')
      await configStore.refresh()
      await refreshCeilingState()
      activity.record({
        source: 'user',
        intent: enable ? '开启噪音封顶启动时自动应用' : '关闭噪音封顶启动时自动应用',
        requestedValue: enable,
        outcome: 'applied',
        reversible: 'b',
      })
      return true
    } catch (error) {
      Message.error(error instanceof Error ? error.message : '启动时自动应用设置失败')
      await configStore.refresh().catch(() => undefined)
      await refreshCeilingState()
      activity.record({
        source: 'user',
        intent: enable ? '开启噪音封顶启动时自动应用' : '关闭噪音封顶启动时自动应用',
        requestedValue: enable,
        outcome: 'failed',
        reversible: 'b',
      })
      return false
    } finally {
      ceilingAutoBusy.value = false
      if (ceilingApplyPending) {
        ceilingApplyPending = false
        void applyCeilingValues()
      }
    }
  }

  /**
   * 滑块停手后下发（模板绑定的是它，不是 applyCeilingValues）。
   *
   * **必须去抖**：Arco 的 a-slider 没有"松手"事件，拖动过程中每走一步都会触发一次
   * change；而一次下发是一整条后端事务（开自定义功耗子状态 + 四次 EC 写入 + 存盘，
   * 实测 1.2~1.6 秒，且全程占着宿主 UI 线程）。一次拖动因此会排出几十条事务，
   * 后面的调用等满 8 秒超时 —— 界面就剩一摞"桥接调用超时"（2026-11-02 现场）。
   *
   * 未启用时只把数字记进配置，不打开命令 23、不写 EC —— 没有"只改数字就悄悄开始封顶"这种暗行为。
   */
  function scheduleCeilingApply(): void {
    if (ceilingApplyTimer !== null) clearTimeout(ceilingApplyTimer)
    ceilingApplyTimer = window.setTimeout(() => {
      ceilingApplyTimer = null
      void applyCeilingValues()
    }, CEILING_APPLY_DEBOUNCE_MS)
  }

  async function applyCeilingValues(): Promise<void> {
    // 开关自己在下发时让一让：否则"关封顶"还在路上，滑块这笔 SetNoiseCeiling(true) 随后执行，
    // 后端会把刚关掉的命令 23 重新打开 —— 用户明明关了，开关又自己亮了。
    const fan = configStore.config?.Fan
    if (!fan) return
    if (ceilingBusy.value || ceilingAutoBusy.value || ceilingApplyInFlight.value) {
      ceilingApplyPending = true
      return
    }
    if (fan.RpmCap === ceilingRpm.value && fan.CeilingTempWallC === ceilingTemp.value) return

    ceilingApplyInFlight.value = true
    const applying = ceilingEnabled.value
    try {
      const res = applying
        ? await AutoFanControl.SetNoiseCeiling(true, ceilingRpm.value, ceilingTemp.value)
        : await AutoFanControl.SaveNoiseCeilingProfile(ceilingRpm.value, ceilingTemp.value)
      if (!res.Success)
        throw new Error(res.Message || (applying ? '应用封顶参数失败' : '记录封顶参数失败'))
      // 强制重拉（refresh 而不是 fetchConfig）：fetchConfig 在配置已加载时直接 return，
      // 不刷新的话 ceilingEnabled / ceilingRpm 永远停在旧值 —— 开关就灰着不动。
      await configStore.refresh()
      await refreshCeilingState()
      Message.success(res.Message || (applying ? '封顶参数已应用' : '噪音封顶参数已记录'))
      activity.record({
        source: 'user',
        intent: applying ? '调整噪音封顶参数' : '记录噪音封顶参数',
        requestedValue: `${ceilingRpm.value} RPM / ${ceilingTemp.value}℃`,
        outcome: 'applied',
        reversible: 'b',
      })
    } catch (error) {
      Message.error(
        error instanceof Error ? error.message : applying ? '应用封顶参数失败' : '记录封顶参数失败',
      )
      // 回到后端真实值: 停在没生效的数字上比报错更糟
      await configStore.refresh().catch(() => undefined)
      // 本次下发还在途时 watch 会跳过配置回写；这里显式把滑块拉回后端值。
      const actualFan = configStore.config?.Fan
      // 在途期间又拖了新值（定时器还没到或已记成 pending）时不能回滚，否则 finally
      // 补发时会把用户的最新值当成「已等于配置」而静默丢掉。
      if (actualFan && !ceilingApplyPending && ceilingApplyTimer === null) {
        ceilingRpm.value = actualFan.RpmCap
        ceilingTemp.value = actualFan.CeilingTempWallC
      }
      // 后端可能已经整体放弃封顶(_ceilingApplied 清掉、命令 23 关掉)，状态标签必须跟着走，
      // 否则卡片还挂着"生效中"。
      await refreshCeilingState()
    } finally {
      ceilingApplyInFlight.value = false
      if (ceilingApplyPending) {
        ceilingApplyPending = false
        void applyCeilingValues()
      }
    }
  }

  /**
   * 控制策略显示值 —— 四态。服务状态读不到时返回「未知」，绝不把 null 当 false 显示成
   * 「EC 自动控制」那样的事实断言（v4 §7：读不到必须显式标注）。
   */
  /**
   * 门禁：固件三档（办公/游戏/狂飙）下风扇由 EC 自己的表管理，曲线编辑不开放。
   */
  /**
   * 曲线接管不再按性能档位设限。
   * 固件三档的 EC 温控表在低负载区压得极低、临近温度墙才跳变("平时很静、95℃ 才猛拉"),
   * 要让风扇随温度平缓跟随, 必须由应用接管; 因此三档与自定义档一视同仁。
   * 保留这个 computed 只是为了让模板与禁用条件少改一处, 恒为 false。
   */
  const locked = computed(() => false)

  const strategyLabel = computed(() => {
    const r = fanStore.curveService
    if (r.value !== null) {
      const label = r.value ? '应用内曲线' : 'EC 自动温控'
      return r.state === 'stale' ? label + ' · 读数过期' : label
    }
    return r.state === 'error' ? '读取失败' : '未知'
  })

  return {
    activeTab,
    curvesReady,
    cpuPoints,
    gpuPoints,
    currentPoints,
    currentTempRange,
    speedRange,
    padding,
    containerRef,
    width,
    height,
    draggingIndex,
    menuVisible,
    menuPos,
    selectedIndex,
    showEdit,
    editForm,
    isServiceRunning,
    locked,
    strategyLabel,
    serviceLoading,
    saveState,
    lastSavedAt,
    canDelete,
    isValidRender,
    onTabChange,
    checkServiceStatus,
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
    applyCeilingValues,
    refreshCeilingState,
    composite,
    safeMapX,
    safeMapY,
    mapX,
    mapY,
    unmapX,
    unmapY,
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
  }
}
