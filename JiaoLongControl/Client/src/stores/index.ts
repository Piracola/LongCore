import { defineStore } from 'pinia'
import { markRaw, type Component } from 'vue'
import { lazyView } from '@/components/common/lazyView'
import { ChartLine, Cpu, Home, Microchip, MonitorCog, Settings } from '@lucide/vue'
import HOME_Page from '@/pages/Home.vue'
import { migratePageId, type PageGroup, type PageId } from '@/stores/pageIds'

export type { PageGroup, PageId }
export { migratePageId } from '@/stores/pageIds'

const PAGE_STORAGE_KEY = 'jl-ui-page'

const useStore = defineStore('store', {
  state: () => {
    let initialPage: PageId = 'home'
    try {
      initialPage = migratePageId(localStorage.getItem(PAGE_STORAGE_KEY))
    } catch {
      /* localStorage 不可用时使用默认页 */
    }
    return {
      SwitchPages: initialPage as PageId,
    }
  },
  actions: {
    setPage(page: PageId) {
      this.SwitchPages = page
      try {
        localStorage.setItem(PAGE_STORAGE_KEY, page)
      } catch {
        /* 忽略持久化失败 */
      }
    },
  },
})

export interface HomeCardItem {
  id: PageId
  title: string
  group: PageGroup
  icon: Component
  page: Component
}

// 概览直接随入口加载，其他页只在恢复上次页面或首次进入时加载。组件定义跨切页复用。
const CPU_Page = lazyView(() => import('@/pages/CPU.vue'))
const Settings_Page = lazyView(() => import('@/pages/Settings.vue'))
const GPU_Page = lazyView(() => import('@/pages/GPU.vue'))
const RyzenSmu_Page = lazyView(() => import('@/pages/RyzenSmu.vue'))
const FanCurveEditor = lazyView(() => import('@/pages/FanCurveEditor.vue'))

const HomeCardType: HomeCardItem[] = [
  { id: 'home', title: '概览', group: 'overview', icon: markRaw(Home), page: HOME_Page },
  { id: 'cpu', title: 'CPU', group: 'perf', icon: markRaw(Cpu), page: CPU_Page },
  { id: 'gpu', title: 'GPU', group: 'perf', icon: markRaw(MonitorCog), page: GPU_Page },
  {
    id: 'fan-curve',
    title: '风扇曲线',
    group: 'thermal',
    icon: markRaw(ChartLine),
    page: FanCurveEditor,
  },
  { id: 'smu', title: 'SMU', group: 'advanced', icon: markRaw(Microchip), page: RyzenSmu_Page },
  { id: 'settings', title: '系统', group: 'system', icon: markRaw(Settings), page: Settings_Page },
]

export { HomeCardType }
export default useStore
