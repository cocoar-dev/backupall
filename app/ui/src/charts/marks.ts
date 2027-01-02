import { computed, onMounted, onUnmounted, ref, type Ref } from 'vue';

/** One mark of a chart at a time is active: under the pointer, or chosen with the arrow keys. The chart is a single tab stop. */
export function useMarks(count: () => number, row = 1) {
  const active = ref<number | null>(null);
  const steps: Record<string, number> = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -row, ArrowDown: row };
  const events = {
    tabindex: 0,
    onFocus: (e: FocusEvent) => { if ((e.target as Element).matches(':focus-visible')) active.value ??= count() - 1; },
    onBlur: () => (active.value = null),
    onPointerleave: (e: PointerEvent) => { if (e.pointerType === 'mouse') active.value = null; },
    onKeydown: (e: KeyboardEvent) => {
      if (e.key === 'Escape') active.value = null;
      const to = e.key === 'Home' ? 0 : e.key === 'End' ? count() - 1 : e.key in steps ? (active.value ?? count() - 1) + steps[e.key]! : null;
      if (to === null) return;
      e.preventDefault();
      active.value = Math.max(0, Math.min(count() - 1, to));
    },
  };
  return { active: computed({ get: () => (active.value !== null && active.value < count() ? active.value : null), set: (i) => (active.value = i) }), events };
}

/** Charts are drawn for the width they have, so that their text keeps its size. */
export function useWidth(element: Ref<HTMLElement | null>) {
  const width = ref(480);
  let observer: ResizeObserver | undefined;
  onMounted(() => {
    observer = new ResizeObserver(([entry]) => { if (entry!.contentRect.width) width.value = Math.round(entry!.contentRect.width); });
    observer.observe(element.value!);
  });
  onUnmounted(() => observer?.disconnect());
  return width;
}

/** Round values from zero to the maximum. */
export function scale(max: number, unit: 'bytes' | 'seconds'): number[] {
  const steps = unit === 'seconds' ? [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400, 28800, 86400] : [1, 2, 5].flatMap((n) => Array.from({ length: 15 }, (_, i) => n * 10 ** i)).sort((a, b) => a - b);
  const step = steps.find((s) => max / s <= 4) ?? Math.ceil(max / 4);
  return Array.from({ length: Math.max(1, Math.ceil(max / step)) + 1 }, (_, i) => i * step);
}
