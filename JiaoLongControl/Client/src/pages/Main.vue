<script setup lang="ts">
import RightSide from '@/components/layout/RightSide.vue'
import TitleBar from '@/components/layout/TitleBar.vue'
import ActivityDrawer from '@/components/layout/ActivityDrawer.vue'
import useStore, { HomeCardType } from '@/stores'

const store = useStore()
</script>

<template>
  <div class="flex flex-col h-screen overflow-hidden text-ink bg-page">
    <TitleBar />
    <nav aria-label="主导航">
      <button
        v-for="item in HomeCardType"
        :key="item.id"
        type="button"
        :aria-current="store.SwitchPages === item.id ? 'page' : undefined"
        :aria-label="item.title"
        @pointerdown="item.preload?.()"
        @focus="item.preload?.()"
        @click="store.setPage(item.id)"
      >
        <component :is="item.icon" :stroke-width="1.9" aria-hidden="true" />
        {{ item.title }}
      </button>
    </nav>
    <main class="flex-1 relative overflow-hidden">
      <RightSide />
    </main>
    <ActivityDrawer />
  </div>
</template>

<style scoped lang="scss">
nav {
  display: grid;
  grid-template-columns: repeat(6, minmax(0, 1fr));
  padding-inline: max(16px, (100% - 1570px) / 2);
  flex-shrink: 0;
  border-bottom: 1px solid var(--hair-strong);
}

button {
  position: relative;
  display: flex;
  align-items: center;
  justify-content: center;
  gap: 12px;
  height: clamp(48px, 6.2vh, 62px);
  cursor: pointer;
  font-size: clamp(16px, 1.3vw, 21px);
  font-weight: 600;
  color: var(--muted);
  transition: background-color var(--dur-press) var(--ease-out);

  svg {
    width: 1.28em;
    height: 1.28em;
  }

  &:hover {
    background: var(--color-overlay);
    color: var(--ink);
  }

  &:focus-visible {
    outline-offset: -4px;
  }

  &[aria-current] {
    color: var(--accent);
    &::after {
      content: '';
      position: absolute;
      bottom: -1px;
      width: 74%;
      height: 4px;
      background: currentColor;
      border-radius: 3px;
    }
  }
}

@media (max-width: 850px) {
  button {
    font-size: 14px;
    gap: 6px;
  }
}
</style>
