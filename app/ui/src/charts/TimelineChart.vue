<script setup lang="ts">
import { CoarIcon, CoarTable } from '@cocoar/vue-ui';
import { computed } from 'vue';
import { count, duration, size, when } from '../format';
import { type Batch, clock, failures, total } from '../reports';
import ChartTip from './ChartTip.vue';
import { useMarks } from './marks';

/** The last 24 hours, a lane for every schedule of a server. */
const props = defineProps<{ batches: Batch[]; now: string }>();
const DAY = 86_400_000;
const end = computed(() => Date.parse(props.now));
const at = (time: number) => Math.max(0, Math.min(1, 1 - (end.value - time) / DAY));
const sorted = computed(() => [...props.batches].sort((a, b) => a.start.localeCompare(b.start)));
const { active, events } = useMarks(() => sorted.value.length);

const what = (b: Batch) => ({ backup: b.schedule ?? ({ schedule: 'Zeitplan', 'before-restore': 'vor Restore' }[b.trigger] ?? 'von Hand'), restore: 'Restore', probe: 'Probe-Restore' })[b.kind];
const state = (b: Batch) => (b.failed.length ? 'failed' : b.end === null ? 'running' : b.cancelled ? 'cancelled' : 'ok');
const lanes = computed(() => {
  const blocks = sorted.value.map((batch, index) => ({ batch, index, from: at(Date.parse(batch.start)), to: at(batch.end ? Date.parse(batch.end) : end.value) }));
  return [...Map.groupBy(blocks, ({ batch }) => `${batch.server}\n${what(batch)}`)].sort(([a], [b]) => a.localeCompare(b, 'de'))
    .map(([, lane]) => ({ server: lane[0]!.batch.server, what: what(lane[0]!.batch), blocks: lane, failed: total(lane, (b) => b.batch.failed.length) }));
});
/** Every fourth full hour of the day, wherever the time zone has it. */
const ticks = computed(() => {
  const quarter = DAY / 96;
  const first = Math.ceil((end.value - DAY) / quarter) * quarter;
  return Array.from({ length: 96 }, (_, i) => first + i * quarter).map((time) => ({ at: at(time), label: clock(time) })).filter((t) => t.label.endsWith(':00') && Number(t.label.slice(0, 2)) % 4 === 0);
});

/** One target may be restored twice in a row. */
const sources = (b: Batch) => [...new Set(b.databases)];
const some = (names: string[]) => (names.length > 3 ? `${names.slice(0, 2).join(', ')} und ${names.length - 2} weitere` : names.join(', '));
const span = (b: Batch) => (b.end ? `${when(b.start)}, ${duration((Date.parse(b.end) - Date.parse(b.start)) / 1000)}` : `${when(b.start)}, läuft`);
const result = (b: Batch) => [
  ...(b.failed.length ? [failures(b.failed.length)] : []), ...(b.cancelled ? [`${b.cancelled} abgebrochen`] : []), ...(b.end === null ? ['läuft'] : []),
  ...(b.end !== null && !b.failed.length && !b.cancelled ? ['fertig'] : []),
].join(', ');
const rows = (b: Batch) => [
  { value: sources(b).length > 3 ? String(sources(b).length) : some(sources(b)), name: sources(b).length > 3 ? 'Quellen' : '' },
  { value: result(b), name: b.failed.length && b.databases.length > 1 ? some(b.failed) : b.bytes ? size(b.bytes) : '' },
];
</script>

<template>
  <figure>
    <div class="lanes" role="group" aria-roledescription="Zeitachse" aria-label="Läufe der letzten 24 Stunden. Mit den Pfeiltasten von Lauf zu Lauf." v-bind="events">
      <div v-for="lane in lanes" :key="lane.server + lane.what" class="lane">
        <div class="name"><strong>{{ lane.server }}</strong> <span class="muted">{{ lane.what }}</span> <span v-if="lane.failed" class="bad failures"><CoarIcon name="circle-x" size="s" />{{ failures(lane.failed) }}</span></div>
        <div class="track">
          <i v-for="t in ticks" :key="t.label" class="tick" :style="{ left: `${t.at * 100}%` }" />
          <span v-for="b in lane.blocks" :key="b.index" class="block" :class="[state(b.batch), { active: active === b.index }]" :style="{ left: `min(${b.from * 100}%, 100% - 5px)`, width: `${(b.to - b.from) * 100}%` }" @pointerenter="active = b.index" @pointerdown="active = b.index" />
          <div aria-live="polite"><ChartTip v-if="lane.blocks.some((b) => b.index === active)" :at="at(Date.parse(sorted[active!]!.start))" top="calc(100% - 4px)" :title="span(sorted[active!]!)" :rows="rows(sorted[active!]!)" /></div>
        </div>
      </div>
      <div class="lane axis" aria-hidden="true"><div class="name" /><div class="track"><span v-for="t in ticks.filter((x) => x.at < 0.93)" :key="t.label" :style="{ left: `${t.at * 100}%` }">{{ t.label }}</span><span class="end">jetzt</span></div></div>
    </div>
    <details>
      <summary>Als Tabelle</summary>
      <div class="scroll">
        <CoarTable compact variant="plain" aria-label="Läufe der letzten 24 Stunden">
          <thead><tr><th>Beginn</th><th>Server</th><th>Was</th><th class="number">Quellen</th><th>Ergebnis</th></tr></thead>
          <tbody><tr v-for="(b, i) in [...sorted].reverse()" :key="i"><td class="nowrap">{{ span(b) }}</td><td>{{ b.server }}</td><td>{{ what(b) }}</td><td class="number">{{ count(sources(b).length, 'Quelle', 'Quellen') }}</td><td>{{ result(b) }}<span v-if="b.failed.length" class="muted">: {{ some(b.failed) }}</span></td></tr></tbody>
        </CoarTable>
      </div>
    </details>
  </figure>
</template>

<style scoped>
figure { container-type: inline-size; }
.lanes { display: grid; }
.lane { display: grid; grid-template-columns: minmax(110px, 200px) minmax(0, 1fr); align-items: center; gap: 0 16px; }
.name { padding: 5px 0; font-size: 13px; line-height: 1.35; overflow-wrap: anywhere; }
.name strong { font-weight: 600; }
.failures { display: inline-flex; align-items: center; gap: 4px; vertical-align: bottom; white-space: nowrap; }
.track { position: relative; align-self: stretch; min-height: 30px; }
.tick { position: absolute; top: 0; bottom: 0; width: 1px; background: var(--coar-border-neutral-tertiary); }
.block { position: absolute; top: 50%; height: 14px; min-width: 5px; transform: translateY(-50%); border-radius: 3px; background: var(--series-1); print-color-adjust: exact; }
/* A larger target than what is painted. */
.block::after { position: absolute; inset: -8px -3px; content: ''; }
.failed { height: 24px; background: var(--status-failed); }
.cancelled { background: var(--coar-border-neutral-secondary); }
.running { background: repeating-linear-gradient(135deg, var(--series-1) 0 5px, color-mix(in srgb, var(--series-1) 55%, transparent) 5px 9px); }
.active { outline: 2px solid var(--coar-focus-color); outline-offset: 1px; }
.axis .track { min-height: 20px; font-size: 12px; color: var(--coar-text-neutral-tertiary); font-variant-numeric: tabular-nums; }
.axis span { position: absolute; top: 2px; transform: translateX(-50%); }
.axis .end { right: 0; transform: none; }
@container (max-width: 560px) {
  .lane { grid-template-columns: minmax(0, 1fr); }
  .name { padding: 6px 0 0; }
  .axis .name { display: none; }
  .axis span:nth-child(even):not(.end) { display: none; }
}
</style>
