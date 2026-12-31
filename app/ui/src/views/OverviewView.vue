<script setup lang="ts">
import { CoarButton, CoarIcon, CoarLink, CoarNotice, useDialog, vTooltip } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { call, overview, useAction } from '../api';
import '../charts/reports.css';
import TimelineChart from '../charts/TimelineChart.vue';
import RulesDialog from '../components/RulesDialog.vue';
import ServerDialog from '../components/ServerDialog.vue';
import { count, size, when } from '../format';
import { day, growth, kinds, loadSummary, type Source, type SourceState, stored, type Summary, total } from '../reports';

const act = useAction();
const dialog = useDialog();
const summary = ref<Summary | null>(null);
watch(overview, async () => { try { summary.value = await loadSummary(); } catch { /* The next look tries again. */ } }, { immediate: true });
const store = computed(() => overview.value!.store);
const orphans = computed(() => total(overview.value!.orphans, (o) => o.backups));

const sources = computed(() => summary.value!.sources);
const of = (...states: SourceState[]) => sources.value.filter((s) => states.includes(s.state));
const secured = computed(() => of('current', 'failed', 'overdue', 'waiting'));
const tiles = computed(() => [
  { label: 'Aktuell', n: of('current').length, icon: 'circle-check', tone: 'good' },
  { label: 'Fehlgeschlagen', n: of('failed').length, icon: 'circle-x', tone: 'bad' },
  { label: 'Überfällig', n: of('overdue').length, icon: 'clock-alert', tone: 'warn' },
  { label: 'Nicht gesichert', n: of('waiting').length + unsecured.value.length, icon: 'shield-alert', tone: 'warn' },
]);
/** The database "postgres" is made by the server itself and usually empty. */
const unsecured = computed(() => of('none').filter((s) => s.kind !== 'postgres' || s.database !== 'postgres'));
const aside = computed(() => [[of('excluded').length, 'ausgenommen'], [of('paused').length, 'pausiert']].filter(([n]) => n).map(([n, what]) => `${n} ${what}`).join(', '));

type Task = { key: string; tone: 'bad' | 'warn' | 'muted'; icon: string; title: string; reason: string; action?: { label: string; icon: string; run: () => unknown }; history?: boolean };
const noun = (list: Source[], one = list.length === 1) => (list[0]!.kind === 's3' ? (one ? 'Bucket' : 'Buckets') : one ? 'Datenbank' : 'Datenbanken');
const names = (list: Source[]) => {
  const shown = list.slice(0, list.length > 4 ? 3 : 4).map((s) => s.database);
  if (list.length > 4) return `${shown.join(', ')} und ${list.length - 3} weitere`;
  return shown.length > 1 ? `${shown.slice(0, -1).join(', ')} und ${shown.at(-1)}` : shown[0]!;
};
const grouped = (list: Source[], more: (s: Source) => string | null = () => null) => [...Map.groupBy(list, (s) => `${s.serverId} ${more(s) ?? ''}`)].map(([key, group]) => ({ key, group, first: group[0]! }));
const oldest = (list: Source[]) => {
  const dates = list.map((s) => s.last).filter((d) => d !== null).sort();
  return dates.length < list.length ? (list.length === 1 ? 'Es gibt noch kein Backup.' : 'Nicht alle haben schon ein Backup.') : `Letzter guter Stand: ${when(dates[0]!)}.`;
};
const secure = (list: Source[], label = 'Jetzt sichern') => ({ label, icon: 'play', run: () => act(() => call('POST', `/servers/${list[0]!.serverId}/backup`, { databases: list.map((s) => s.database) }), 'Backup eingereiht.') });
const sentence = (text: string) => (/[.!?…]$/.test(text) ? text : `${text}.`);

const tasks = computed<Task[]>(() => [
  ...overview.value!.servers.filter((s) => s.error).map((s): Task => ({
    key: `server ${s.id}`, tone: 'bad', icon: 'server', title: `Keine Verbindung zu ${s.name}`, reason: s.error!,
    action: { label: 'Neu versuchen', icon: 'refresh-cw', run: () => act(() => call('POST', `/servers/${s.id}/refresh`), 'Verbunden.') },
  })),
  ...grouped(of('failed'), (s) => s.message).map(({ key, group, first }): Task => ({
    key: `failed ${key}`, tone: 'bad', icon: 'circle-x', title: `${group.length === 1 ? 'Backup' : 'Backups'} von ${names(group)} gescheitert`,
    reason: `${sentence(first.message ?? 'Der Grund ist nicht bekannt')} ${oldest(group)}`, action: secure(group, 'Erneut sichern'), history: true,
  })),
  ...grouped(of('overdue'), (s) => s.due).map(({ key, group, first }): Task => ({
    key: `overdue ${key}`, tone: 'warn', icon: 'clock-alert', title: `${group.length === 1 ? 'Backup' : 'Backups'} von ${names(group)} überfällig`,
    reason: `Fällig war ${when(first.due!)}. ${oldest(group)}`, action: secure(group), history: true,
  })),
  ...grouped(sources.value.filter((s) => s.proven === false)).map(({ key, group }): Task => ({
    key: `probe ${key}`, tone: 'bad', icon: 'shield-alert', title: `Probe-Restore von ${names(group)} gescheitert`, reason: 'Das neueste Backup ließ sich nicht wiederherstellen.', history: true,
  })),
  ...(store.value.free !== null && store.value.free < store.value.total! / 10 ? [{ key: 'store', tone: 'warn', icon: 'hard-drive', title: 'Der Speicher wird knapp', reason: `Noch ${size(store.value.free)} von ${size(store.value.total!)} frei.` } as Task] : []),
  ...grouped(unsecured.value).map(({ key, group, first }): Task => ({
    key: `none ${key}`, tone: 'warn', icon: 'shield-alert', title: `${group.length} ${noun(group)} auf ${first.server} ohne Zeitplan`, reason: `${names(group)}. Eine Regel nimmt auch künftige mit.`,
    action: { label: 'Regeln', icon: 'list-filter', run: () => { const server = overview.value!.servers.find((s) => s.id === first.serverId)!; dialog.open(RulesDialog, { title: `Regeln für ${server.name}`, size: 'l', closeOnBackdropClick: false }, { server }); } },
  })),
  ...grouped(of('waiting'), (s) => s.next).map(({ key, group, first }): Task => ({
    key: `waiting ${key}`, tone: 'muted', icon: 'clock', title: `${group.length} ${noun(group)} auf ${first.server} vor dem ersten Backup`, reason: `${names(group)}.${first.next ? ` Das erste Backup kommt ${when(first.next)}.` : ''}`, action: secure(group),
  })),
]);
const done = computed(() => total(summary.value!.timeline, (b) => b.databases.length));
const wrong = computed(() => total(summary.value!.timeline, (b) => b.failed.length));

const today = computed(() => summary.value!.days.at(-1)!);
const used = computed(() => stored(today.value));
const parts = computed(() => {
  const { free, total: all } = store.value;
  const own = kinds.map((k) => ({ ...k, bytes: today.value.storage?.[k.key] ?? 0 })).filter((k) => k.bytes);
  return free === null || all === null ? own : [...own, { key: 'other', name: 'anderes', color: 'color-mix(in srgb, var(--coar-border-neutral-secondary) 45%, transparent)', bytes: Math.max(0, all - free - (used.value ?? 0)) }];
});
const proven = computed(() => secured.value.filter((s) => s.proven).length);
const addServer = () => dialog.open(ServerDialog, { title: 'Quelle hinzufügen' });
</script>

<template>
  <div v-if="!overview!.servers.length" class="page first">
    <div class="tight"><h1>Was soll gesichert werden?</h1><p class="muted">Zuerst einen PostgreSQL-Server oder einen S3-Speicher hinzufügen. Datenbanken und Buckets findet die App selbst.</p></div>
    <div><CoarButton icon-start="plus" @click="addServer">Quelle hinzufügen</CoarButton></div>
    <p v-if="orphans" class="muted">Im Backup-Ordner {{ orphans === 1 ? 'liegt' : 'liegen' }} schon {{ count(orphans, 'Backup', 'Backups') }} von früher. <CoarLink :to="{ name: 'databases' }">Ansehen</CoarLink></p>
  </div>
  <div v-else-if="summary" class="page">
    <div class="tight">
      <h1>{{ day(today.date, { weekday: 'long', day: 'numeric', month: 'long' }) }}</h1>
      <p class="muted">{{ secured.length ? `${of('current').length} von ${count(secured.length, 'gesicherten Quelle ist', 'gesicherten Quellen sind')} aktuell.` : 'Noch ist nichts gesichert.' }} <template v-if="aside">Nicht mitgezählt: {{ aside }}.</template></p>
    </div>
    <CoarNotice v-if="!tasks.length && secured.length" variant="success">Alles ist gesichert. Es gibt nichts zu tun.</CoarNotice>
    <dl class="panel figures" data-testid="states">
      <div v-for="t in tiles" :key="t.label"><dt class="row"><CoarIcon :name="t.icon" size="s" :class="t.n ? t.tone : 'muted'" />{{ t.label }}</dt><dd class="big">{{ t.n }}</dd></div>
    </dl>
    <section v-if="tasks.length" class="panel" aria-label="Zu tun">
      <header><h2>Zu tun</h2></header>
      <ul class="tasks">
        <li v-for="t in tasks" :key="t.key">
          <CoarIcon :name="t.icon" :class="t.tone" />
          <div class="grow"><strong>{{ t.title }}</strong><p class="muted reason">{{ t.reason }}</p></div>
          <div class="row">
            <CoarButton v-if="t.history" variant="ghost" size="s" :to="{ name: 'runs' }">Verlauf</CoarButton>
            <CoarButton v-if="t.action" variant="secondary" size="s" :icon-start="t.action.icon" @click="t.action.run()">{{ t.action.label }}</CoarButton>
          </div>
        </li>
      </ul>
    </section>
    <section class="panel" aria-label="Letzte 24 Stunden">
      <header class="row"><h2 class="grow">Letzte 24 Stunden</h2><span v-if="done" class="muted small">{{ count(done, 'Lauf', 'Läufe') }}, {{ wrong ? `davon ${wrong} gescheitert` : 'keiner gescheitert' }}</span></header>
      <div class="panel-body"><TimelineChart v-if="done" :batches="summary.timeline" :now="summary.now" /><p v-else class="muted">In dieser Zeit ist nichts gelaufen.</p></div>
    </section>
    <div class="panels">
      <section class="panel" aria-label="Letzte 14 Tage">
        <header class="row"><h2 class="grow">Letzte 14 Tage</h2><CoarLink size="s" :to="{ name: 'reports' }">Berichte</CoarLink></header>
        <ol class="panel-body strip">
          <li v-for="d in summary.days" :key="d.date" v-tooltip="d.ok ? `${size(d.bytes)} gesichert` : ''" :class="{ today: d === today }">
            <span class="muted">{{ day(d.date, { weekday: 'short' }) }}</span> <strong>{{ day(d.date, { day: 'numeric' }) }}.</strong>
            <CoarIcon :name="d.failed ? 'circle-x' : d.ok ? 'circle-check' : 'minus'" :class="d.failed ? 'wrong' : d.ok ? 'good' : 'muted'" />
            <span :class="d.failed ? 'bad' : 'muted'">{{ d.failed || d.ok || '–' }}<span :class="d.failed ? 'word' : 'visually-hidden'">&nbsp;{{ d.failed ? 'Fehler' : d.ok === 1 ? 'Backup' : 'Backups' }}</span></span>
          </li>
        </ol>
      </section>
      <section class="panel" aria-label="Nächste Läufe">
        <header><h2>Nächste Läufe</h2></header>
        <ul v-if="summary.next.length" class="tasks">
          <li v-for="n in summary.next.slice(0, 6)" :key="n.name ?? ''"><strong class="time">{{ when(n.at) }}</strong><span class="grow">{{ n.name ?? 'Probe-Restore' }}</span><span class="muted">{{ n.name ? count(n.sources, 'Quelle', 'Quellen') : 'neueste Backups' }}</span></li>
        </ul>
        <p v-else class="panel-body muted">Kein Zeitplan sichert etwas.</p>
      </section>
      <section class="panel" aria-label="Speicher">
        <header><h2>Speicher</h2></header>
        <div class="panel-body">
          <p><span class="big">{{ used === null ? '–' : size(used) }}</span> <span class="muted">Backups<template v-if="store.free !== null">, {{ size(store.free) }} von {{ size(store.total!) }} frei</template></span></p>
          <template v-if="store.total">
            <div class="meter" aria-hidden="true"><i v-for="p in parts" :key="p.key" :style="{ width: `${(p.bytes / store.total) * 100}%`, background: p.color }" /></div>
            <ul class="legend"><li v-for="p in parts" :key="p.key"><i :style="{ background: p.color }" />{{ p.name }} {{ size(p.bytes) }}</li></ul>
          </template>
          <p v-if="summary.perWeek" class="muted small">{{ growth(summary.perWeek, size) }}</p>
        </div>
      </section>
      <section v-if="secured.some((s) => s.last)" class="panel" aria-label="Probe-Restore">
        <header><h2>Wiederherstellbar?</h2></header>
        <div class="panel-body">
          <p v-if="proven">Bei {{ proven }} von {{ count(secured.length, 'gesicherten Quelle', 'gesicherten Quellen') }} hat das neueste Backup den Probe-Restore bestanden.</p>
          <p v-else>Noch kein aktuelles Backup wurde geprobt. Erst ein Probe-Restore zeigt, dass es sich wirklich wiederherstellen lässt.</p>
          <div v-if="!overview!.settings.probes"><CoarButton variant="secondary" size="s" :to="{ name: 'settings' }">Regelmäßig proben</CoarButton></div>
        </div>
      </section>
    </div>
  </div>
</template>

<style scoped>
.first { max-width: 640px; margin-top: 10vh; }
.warn { color: var(--coar-text-semantic-warning-subtle); }
.tasks { margin: 0; padding: 0; list-style: none; }
.tasks li { display: flex; flex-wrap: wrap; align-items: center; gap: 6px 12px; padding: 10px 16px; border-top: 1px solid var(--coar-border-neutral-tertiary); }
.tasks .grow { flex-basis: 200px; }
.tasks strong { font-weight: 600; }
.reason { overflow-wrap: anywhere; }
.time { min-width: 150px; }
.strip { grid-template-columns: repeat(7, minmax(0, 1fr)); gap: 4px; margin: 0; list-style: none; container-type: inline-size; }
.strip li { display: grid; justify-items: center; gap: 2px; padding: 6px 0; font-size: 12px; border-radius: 6px; white-space: nowrap; }
.strip strong { font-weight: 600; }
.today { background: var(--coar-background-neutral-secondary); }
.meter { display: flex; gap: 2px; height: 10px; border-radius: 5px; overflow: hidden; background: var(--coar-background-neutral-tertiary); }
/* The icon above says the same. */
@container (max-width: 400px) { .word { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); } }
@media (max-width: 700px) { .tasks .row { margin-left: 32px; } .tasks .row:empty { display: none; } }
</style>
