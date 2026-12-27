import { defineStore } from 'pinia'
import { markRaw, type Component } from 'vue'
import { lazyPage } from '@/components/common/lazyView'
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
  preload?: () => void
}

// 概览随入口加载，其余分包等恢复上次页面或用户操作导航按钮后再取。
const HomeCardType: HomeCardItem[] = [
  { id: 'home', title: '概览', group: 'overview', icon: markRaw(Home), page: HOME_Page },
  {
    id: 'cpu',
    title: 'CPU',
    group: 'perf',
    icon: markRaw(Cpu),
    ...lazyPage(() => import('@/pages/CPU.vue')),
  },
  {
    id: 'gpu',
    title: 'GPU',
    group: 'perf',
    icon: markRaw(MonitorCog),
    ...lazyPage(() => import('@/pages/GPU.vue')),
  },
  {
    id: 'fan-curve',
    title: '风扇曲线',
    group: 'thermal',
    icon: markRaw(ChartLine),
    ...lazyPage(() => import('@/pages/FanCurveEditor.vue')),
  },
  {
    id: 'smu',
    title: 'SMU',
    group: 'advanced',
    icon: markRaw(Microchip),
    ...lazyPage(() => import('@/pages/RyzenSmu.vue')),
  },
  {
    id: 'settings',
    title: '系统',
    group: 'system',
    icon: markRaw(Settings),
    ...lazyPage(() => import('@/pages/Settings.vue')),
  },
]

export function preloadPage(id: PageId) {
  HomeCardType.find((item) => item.id === id)?.preload?.()
}

export { HomeCardType }
export default useStore
