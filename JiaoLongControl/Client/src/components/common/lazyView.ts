import { defineAsyncComponent, h, type Component } from 'vue'

/** 页面和图表均从本地分包加载。资源缺失或超时时保留导航和重试入口。 */
export function lazyView(
  load: () => Promise<{ default: Component }>,
  kind: '页面' | '图表' = '页面',
) {
  return defineAsyncComponent({
    suspensible: kind === '页面',
    async loader() {
      // Suspense 内不走 defineAsyncComponent 的 timeout，需要给加载本身设上限。
      let timer: ReturnType<typeof setTimeout> | undefined
      const timeout = new Promise<never>((_, reject) => {
        timer = setTimeout(() => reject(new Error(`${kind}加载超时`)), 10_000)
      })
      try {
        return (await Promise.race([load(), timeout])).default
      } finally {
        clearTimeout(timer)
      }
    },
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
