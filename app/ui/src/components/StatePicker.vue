<script setup lang="ts">
import { CoarIcon, CoarTag } from '@cocoar/vue-ui';
import { computed, nextTick, ref, useId, watch } from 'vue';
import type { Backup } from '../api';
import { count, size, triggers, when } from '../format';
import { exact } from '../reports';

/** The states of a source on a line, the newest at the right. They stand evenly: kept ones are days apart, later months. */
const props = defineProps<{ states: Backup[] }>();
const chosen = defineModel<string>({ required: true });
const group = useId();
const points = computed(() => [...props.states].sort((a, b) => a.createdAt.localeCompare(b.createdAt)));
const state = computed(() => props.states.find((s) => s.id === chosen.value));
/** As many dates as have room. The newest always has one. */
const step = computed(() => Math.max(points.value.length > 10 ? 3 : points.value.length > 5 ? 2 : 1, Math.ceil(points.value.length / 12)));
const date = (s: Backup) => exact(s.createdAt).slice(0, 6);
const facts = (s: Backup) => (s.bucket ? `${count(s.bucket.objects, 'Datei', 'Dateien')}, ${size(s.bucket.size)}` : `${size(s.size)}, PostgreSQL ${s.version}, ${count(s.tables ?? 0, 'Tabelle', 'Tabellen')}`);

const line = ref<HTMLElement | null>(null);
watch(points, () => nextTick(() => line.value?.querySelector('input:checked')?.scrollIntoView({ block: 'nearest', inline: 'center' })), { immediate: true });
</script>

<template>
  <div class="stack">
    <div ref="line" class="line" role="radiogroup" aria-label="Stand">
      <label v-for="(s, i) in points" :key="s.id" :title="`${when(s.createdAt)}, ${facts(s)}`">
        <span class="mark"><CoarIcon v-if="s.probe" :name="s.probe.ok ? 'check' : 'x'" size="s" :class="s.probe.ok ? 'passed' : 'failed'" /></span>
        <input v-model="chosen" type="radio" :name="group" :value="s.id" :aria-label="when(s.createdAt)" />
        <i />
        <span class="date small">{{ (points.length - 1 - i) % step === 0 ? date(s) : '' }}</span>
      </label>
    </div>
    <div v-if="state" class="row" aria-live="polite">
      <div class="grow"><p class="big">{{ when(state.createdAt) }}</p><p class="muted">{{ facts(state) }}. Anlass: {{ triggers[state.trigger] ?? state.trigger }}.</p></div>
      <CoarTag v-if="state.probe" size="s" :variant="state.probe.ok ? 'success' : 'error'" :title="state.probe.message">{{ state.probe.ok ? 'Probe-Restore bestanden' : 'Probe-Restore gescheitert' }}</CoarTag>
      <CoarTag v-else size="s">zurückgelesen</CoarTag>
    </div>
  </div>
</template>

<style scoped>
.line { position: relative; display: flex; overflow-x: auto; }
label { position: relative; display: grid; flex: 1 0 28px; max-width: 90px; grid-template-rows: 18px 28px 20px; justify-items: center; align-items: center; cursor: pointer; }
/* The line between the points, from the first to the last. */
label::before { position: absolute; top: 31px; left: 0; right: 0; height: 2px; background: var(--coar-border-neutral-secondary); content: ''; }
label:first-child::before { left: 50%; }
label:last-child::before { right: 50%; }
input { position: absolute; top: 18px; width: 28px; height: 28px; margin: 0; opacity: 0; cursor: pointer; }
i { position: relative; width: 12px; height: 12px; box-sizing: border-box; border-radius: 50%; background: var(--series-1); box-shadow: 0 0 0 2px var(--coar-background-neutral-primary); pointer-events: none; }
label:hover i { width: 15px; height: 15px; }
input:checked + i { width: 18px; height: 18px; box-shadow: 0 0 0 5px color-mix(in srgb, var(--series-1) 22%, var(--coar-background-neutral-primary)); }
input:focus-visible + i { outline: 2px solid var(--coar-focus-color); outline-offset: 5px; }
.date { color: var(--coar-text-neutral-tertiary); white-space: nowrap; font-variant-numeric: tabular-nums; }
.passed.passed { color: var(--status-ok); }
.failed.failed { color: var(--status-failed); }
</style>
