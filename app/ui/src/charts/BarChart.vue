<script setup lang="ts">
import { CoarTable } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import ChartTip from './ChartTip.vue';
import { scale, useMarks, useWidth } from './marks';

/** Columns over time, stacked when there is more than one series. A value of null is not known. */
const props = defineProps<{
  label: string; bars: { label: string; title: string; values: (number | null)[] }[]; series: { name: string; color: string }[]; unit: 'bytes' | 'seconds'; format: (value: number) => string; mark: 'last' | 'highest';
}>();
const box = ref<HTMLElement | null>(null);
const width = useWidth(box);
const { active, events } = useMarks(() => props.bars.length);
const height = 200, top = 20, bottom = 24;

const sum = (values: (number | null)[]) => (values.every((v) => v === null) ? null : values.reduce<number>((a, v) => a + (v ?? 0), 0));
const sums = computed(() => props.bars.map((b) => sum(b.values)));
const highest = computed(() => Math.max(...sums.value.map((s) => s ?? 0)));
const ticks = computed(() => scale(highest.value, props.unit));
const left = computed(() => Math.max(...ticks.value.map((t) => props.format(t).length)) * 6.6 + 10);
const slot = computed(() => (width.value - left.value) / props.bars.length);
const thick = computed(() => Math.min(24, Math.max(2, slot.value * 0.66)));
const x = (i: number) => left.value + slot.value * (i + 0.5);
const y = (value: number) => top + (height - top - bottom) * (1 - value / ticks.value.at(-1)!);
/** As many labels as have room, counted from the newest, which the edge may push towards the one before. */
const every = computed(() => {
  const long = Math.max(...props.bars.map((b) => b.label.length));
  return Math.ceil((long * 7 + 10 + Math.max(0, long * 3.1 - slot.value / 2)) / slot.value);
});

const columns = computed(() => props.bars.map((bar, i) => {
  let base = 0;
  const parts = bar.values.map((value, s) => ({ value: value ?? 0, color: props.series[s]!.color })).filter((p) => p.value > 0);
  return parts.map((part, n) => {
    const from = y(base) - (n ? 2 : 0);
    base += part.value;
    const to = Math.min(y(base), from - 1);
    const round = n === parts.length - 1 ? Math.min(4, thick.value / 2, from - to) : 0;
    const l = x(i) - thick.value / 2;
    return { color: part.color, d: `M${l} ${from}V${to + round}q0 ${-round} ${round} ${-round}h${thick.value - 2 * round}q${round} 0 ${round} ${round}V${from}z` };
  });
}));
const marked = computed(() => (props.mark === 'last' ? sums.value.length - 1 : sums.value.lastIndexOf(highest.value)));
/** Above its column, and above the neighbours it would cover. */
const mark = computed(() => {
  const value = sums.value[marked.value];
  if (!value) return null;
  const half = props.format(value).length * 3.6;
  const at = Math.min(x(marked.value), width.value - half);
  return { text: props.format(value), x: at, y: Math.min(...sums.value.filter((_, i) => Math.abs(x(i) - at) < half + thick.value / 2).map((s) => y(s ?? 0))) - 6 };
});
const text = (value: number | null) => (value === null ? 'nicht bekannt' : props.format(value));
const rows = (i: number) => {
  const values = props.bars[i]!.values;
  if (sums.value[i] === null || props.series.length === 1) return [{ value: text(sums.value[i]!) }];
  return [...props.series.map((s, n) => ({ value: text(values[n]!), name: s.name, color: s.color })), { value: text(sums.value[i]!), name: 'zusammen' }];
};
</script>

<template>
  <figure>
    <ul v-if="series.length > 1" class="legend"><li v-for="s in series" :key="s.name"><i :style="{ background: s.color }" />{{ s.name }}</li></ul>
    <div ref="box" class="box" role="group" aria-roledescription="Diagramm" :aria-label="`${label}. Mit den Pfeiltasten von Säule zu Säule.`" v-bind="events">
      <svg :viewBox="`0 0 ${width} ${height}`" aria-hidden="true">
        <g v-for="t in ticks" :key="t"><line class="grid" :x1="left" :x2="width" :y1="y(t)" :y2="y(t)" /><text :x="left - 8" :y="y(t) + 4" text-anchor="end">{{ t ? format(t) : 0 }}</text></g>
        <rect v-if="active !== null" class="hover" :x="x(active) - slot / 2" :y="top" :width="slot" :height="height - top - bottom" />
        <g v-for="(parts, i) in columns" :key="i"><path v-for="part in parts" :key="part.color" :d="part.d" :fill="part.color" /></g>
        <text v-if="mark" class="value" :x="mark.x" :y="mark.y" text-anchor="middle">{{ mark.text }}</text>
        <template v-for="(bar, i) in bars" :key="i"><text v-if="(bars.length - 1 - i) % every === 0" :x="Math.min(x(i), width - bar.label.length * 3.1)" :y="height - 6" text-anchor="middle">{{ bar.label }}</text></template>
        <rect v-for="(bar, i) in bars" :key="bar.title" class="hit" :x="x(i) - slot / 2" y="0" :width="slot" :height="height" @pointerenter="active = i" @pointerdown="active = i" />
      </svg>
      <div aria-live="polite"><ChartTip v-if="active !== null" :at="x(active) / width" :top="`${height - 4}px`" :title="bars[active]!.title" :rows="rows(active)" /></div>
    </div>
    <details>
      <summary>Als Tabelle</summary>
      <div class="scroll">
        <CoarTable compact variant="plain" :aria-label="label">
          <thead><tr><th>Zeitraum</th><th v-for="s in series" :key="s.name" class="number">{{ s.name }}</th></tr></thead>
          <tbody><tr v-for="bar in bars" :key="bar.title"><td class="nowrap">{{ bar.title }}</td><td v-for="(s, n) in series" :key="s.name" class="number nowrap">{{ text(bar.values[n]!) }}</td></tr></tbody>
        </CoarTable>
      </div>
    </details>
  </figure>
</template>
