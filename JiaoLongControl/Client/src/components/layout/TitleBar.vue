<script setup lang="ts">
import { History } from '@lucide/vue'
import { Window } from '@/utils/bridge'
import { useActivityStore } from '@/stores/activity'

const activity = useActivityStore()

function handleMouseDown(e: MouseEvent) {
  if (e.button === 0) {
    Window.Drag()
  }
}
</script>

<template>
  <div class="title-bar">
    <div class="drag-region" @mousedown="handleMouseDown">
      <svg class="mark" viewBox="0 0 44 24" fill="currentColor" aria-hidden="true">
        <path
          d="M6 1h8L9 17h10l-2 6H1a1 1 0 0 1-1-1zM28 1h16l-2 6H31l-3 10h11l-2 6H22q-4 0-3-4l4-14q1-4 5-4Z"
        />
      </svg>
      <span class="title">LongCore</span>
      <span class="sub">蛟龙 16 Pro 硬件控制中心</span>
    </div>
    <div class="window-actions">
      <button
        class="action-btn"
        :aria-pressed="activity.open"
        aria-label="最近活动"
        title="最近活动"
        @click="activity.toggle"
      >
        <History class="w-3.5 h-3.5" :stroke-width="2" />
      </button>
      <button class="action-btn" aria-label="最小化" @click="Window.Minimize()">
        <icon-minus />
      </button>
      <button class="action-btn" aria-label="最大化或还原" @click="Window.Maximize()">
        <span class="maximize" />
      </button>
      <button class="action-btn close" aria-label="关闭" @click="Window.Close()">
        <icon-close />
      </button>
    </div>
  </div>
</template>

<style scoped lang="scss">
.title-bar {
  display: flex;
  justify-content: space-between;
  align-items: center;
  height: var(--title-height);
  flex-shrink: 0;
  user-select: none;
  background: var(--bg-app);

  .drag-region {
    flex: 1;
    height: 100%;
    display: flex;
    align-items: center;
    gap: 10px;
    padding-left: 22px;
    -webkit-app-region: drag;

    .mark {
      width: 36px;
      height: 20px;
      color: var(--accent);
      flex-shrink: 0;
    }

    .title {
      color: var(--ink);
      font-size: 20px;
      font-weight: 750;
      letter-spacing: -0.02em;
    }

    .sub {
      margin-left: 9px;
      border-left: 1px solid var(--hair-strong);
      padding-left: 18px;
      color: var(--ink);
      font-size: 16px;
      font-weight: 600;
    }
  }

  .window-actions {
    display: flex;
    align-items: stretch;
    height: 100%;
    -webkit-app-region: no-drag;

    .maximize {
      width: 12px;
      height: 12px;
      border: 1.5px solid currentColor;
      border-radius: 2px;
    }

    .action-btn {
      display: flex;
      align-items: center;
      justify-content: center;
      height: 100%;
      width: 52px;
      padding: 0;
      border: 0;
      background: transparent;
      color: var(--ink);
      font-size: 16px;
      cursor: pointer;
      transition: background-color var(--dur-press) var(--ease-out);

      &:hover {
        background-color: var(--color-overlay-strong);
        color: var(--ink);
      }

      &:active {
        background-color: var(--color-overlay-strong);
      }

      &:focus-visible {
        outline: 2px solid var(--accent);
        outline-offset: -2px;
      }

      &.close:hover {
        background-color: #e81123;
        color: white;
      }
    }
  }
}
</style>
