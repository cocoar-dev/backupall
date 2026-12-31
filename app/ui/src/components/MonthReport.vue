<script setup lang="ts">
import { CoarButton, CoarLink, CoarNotice, CoarSelect, CoarSpinner } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { useRouter } from 'vue-router';
import DayCalendar from '../charts/DayCalendar.vue';
import SourceBars from '../charts/SourceBars.vue';
import '../charts/reports.css';
import { count, duration, number, size } from '../format';
import { csvOf, day, exact, failures, growth, loadReport, monthName, percent, type Report, stored, total } from '../reports';
import ProblemList from './ProblemList.vue';
import StorageChart from './StorageChart.vue';

const props = defineProps<{ month: string }>();
const router = useRouter();
const report = ref<Report | null>(null);
const error = ref('');
loadReport(`month=${props.month}`).then((r) => (report.value = r)).catch((e: Error) => (error.value = e.message));

const months = computed(() => report.value!.months.map((m) => ({ value: m, label: monthName(m) })));
const show = (month: string | null) => router.push({ name: 'reports', params: { month } });
const days = computed(() => report.value!.days);
const ok = computed(() => total(days.value, (d) => d.ok));
const failed = computed(() => total(days.value, (d) => d.failed));
const open = computed(() => report.value!.problems.filter((p) => p.open));
const running = computed(() => report.value!.to === report.value!.today);
const verdict = computed(() => {
  if (!ok.value && !failed.value) return 'keine Backups';
  if (!failed.value) return 'alle Backups erfolgreich';
  if (!open.value.length) return 'jeder Fehler wurde nachgeholt';
  return `${count(open.value.length, 'Quelle', 'Quellen')} zuletzt ohne gutes Backup`;
});
const noted = computed(() => days.value.filter((d) => d.storage));
const facts = computed(() => {
  const { sources, probes, restores, perWeek } = report.value!;
  const end = noted.value.length ? stored(noted.value.at(-1)!)! : 0;
  const more = noted.value.length > 1 ? end - stored(noted.value[0]!)! : 0;
  return [
    ['Quellen mit Backup', String(sources.length)],
    ['Belegter Speicher', `${size(end)}${more ? `, ${more > 0 ? 'plus' : 'minus'} ${size(Math.abs(more))}` : ''}`],
    ['Gesichert', `${size(total(days.value, (d) => d.bytes))} in ${duration(total(days.value, (d) => d.seconds))}`],
    ['Erfolgsquote', ok.value + failed.value ? percent(ok.value, ok.value + failed.value) : '–'],
    ['Probe-Restores', probes.ok + probes.failed ? `${probes.ok} von ${probes.ok + probes.failed} bestanden` : 'keine'],
    ['Wiederherstellungen', restores.ok + restores.failed ? `${restores.ok}${restores.last ? `, zuletzt ${restores.last.database}, ${exact(restores.last.at)}` : ''}${restores.failed ? `, ${failures(restores.failed)}` : ''}` : 'keine'],
    ...(growth(perWeek, size) ? [['Ausblick', growth(perWeek, size)]] : []),
  ];
});
const print = () => window.print();
</script>

<template>
  <div class="page">
    <div class="row no-print">
      <CoarButton variant="ghost" icon-start="arrow-left" :to="{ name: 'reports' }">Berichte</CoarButton>
      <span class="grow" />
      <template v-if="report">
        <CoarLink :href="csvOf(`month=${month}`)" download>Läufe als CSV</CoarLink>
        <CoarSelect :model-value="month" :options="months" width="content" aria-label="Monat" @update:model-value="show" />
        <CoarButton icon-start="printer" @click="print">Drucken / als PDF</CoarButton>
      </template>
    </div>
    <CoarNotice v-if="error" variant="error">{{ error }}</CoarNotice>
    <CoarSpinner v-else-if="!report" />
    <article v-else class="panel sheet">
      <header class="tight">
        <p class="muted small">backupall, {{ running ? 'Stand vom' : 'erstellt am' }} {{ day(report.today, { day: 'numeric', month: 'long', year: 'numeric' }) }}</p>
        <h1>{{ monthName(month) }}: {{ verdict }}</h1>
      </header>
      <p v-if="ok + failed">{{ failed ? `${number(ok)} von ${number(ok + failed)} Backups waren erfolgreich.` : `${count(ok, 'Backup', 'Backups')}, kein Fehler.` }} <template v-if="open.length">Ohne gutes Backup nach dem letzten Fehler: {{ open.map((p) => p.database).join(', ') }}.</template></p>
      <dl><template v-for="[name, value] in facts" :key="name"><dt>{{ name }}</dt><dd>{{ value }}</dd></template></dl>
      <section class="stack"><h2>Tage</h2><DayCalendar :days="days" /></section>
      <section v-if="noted.length" class="stack"><h2>Belegter Speicher</h2><StorageChart :report="report" /></section>
      <section v-if="report.sources.length" class="stack"><h2>Größte Quellen</h2><SourceBars :sources="report.sources" :top="8" /></section>
      <section v-if="report.problems.length" class="stack"><h2>Fehler</h2><ProblemList :problems="report.problems" /></section>
    </article>
  </div>
</template>

<style scoped>
.page { max-width: 820px; }
.sheet { display: grid; grid-template-columns: minmax(0, 1fr); gap: 24px; padding: 32px; }
.sheet > header { padding: 0; }
.sheet .stack { grid-template-columns: minmax(0, 1fr); gap: 12px; }
dl { display: grid; grid-template-columns: max-content minmax(0, 1fr); gap: 6px 24px; margin: 0; }
dt { color: var(--coar-text-neutral-secondary); }
dd { margin: 0; }
@media (max-width: 700px) {
  .sheet { padding: 20px 16px; }
  dl { grid-template-columns: minmax(0, 1fr); gap: 0; }
  dd { margin-bottom: 8px; }
}
@media print { .sheet { padding: 0; border: 0; break-inside: auto; } }
</style>
