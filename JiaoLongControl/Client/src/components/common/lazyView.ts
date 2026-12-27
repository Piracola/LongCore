import { defineAsyncComponent, h, type Component } from 'vue'

type ViewLoader = () => Promise<{ default: Component }>
type ViewKind = '页面' | '图表'

// Suspense 内不走 defineAsyncComponent 的 timeout。预取和正式加载共用同一个有时限的请求。
async function loadWithTimeout(load: ViewLoader, kind: ViewKind) {
  let timer: ReturnType<typeof setTimeout> | undefined
  const timeout = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error(`${kind}加载超时`)), 10_000)
  })
  try {
    return (await Promise.race([load(), timeout])).default
  } finally {
    clearTimeout(timer)
  }
}

/** 导航按钮按下或获得焦点时只取分包，不挂载页面，也不触发硬件读取。 */
export function lazyPage(load: ViewLoader) {
  let pending: Promise<Component> | undefined
  function request() {
    pending ??= loadWithTimeout(load, '页面').catch((error) => {
      pending = undefined
      throw error
    })
    return pending
  }
  return {
    page: createView(request, '页面'),
    // 预取失败或超时，留给正式导航重试。
    preload: () => void request().catch(() => {}),
  }
}

/** 页面和图表均从本地分包加载。资源缺失或超时时保留导航和重试入口。 */
export function lazyView(load: ViewLoader, kind: ViewKind = '页面') {
  return createView(() => loadWithTimeout(load, kind), kind)
}

function createView(loader: () => Promise<Component>, kind: ViewKind) {
  return defineAsyncComponent({
    suspensible: kind === '页面',
    loader,
    errorComponent: () =>
      h('div', { class: 'flex h-full items-center justify-center gap-3', role: 'alert' }, [
        `${kind}加载失败`,
        h(
          'button',
          { class: 'underline', onClick: () => window.location.reload() },
          '重新加载界面',
        ),
      ]),
  })
}
