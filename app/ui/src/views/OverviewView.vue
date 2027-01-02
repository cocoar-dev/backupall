<script setup lang="ts">
import { CoarButton, CoarIcon, CoarLink, CoarTable, useDialog } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { call, overview, useAction } from '../api';
import '../charts/reports.css';
import TimelineChart from '../charts/TimelineChart.vue';
import { useBackups } from '../components/backups';
import RestoreSourceDialog, { type Choice } from '../components/RestoreSourceDialog.vue';
import RulesDialog from '../components/RulesDialog.vue';
import ServerDialog from '../components/ServerDialog.vue';
import { count, size, when } from '../format';
import { type Day, failures, fullDay, growth, kinds, loadSummary, type Source, type SourceState, type Summary, total } from '../reports';

const act = useAction();
const dialog = useDialog();
const router = useRouter();
const { openBackups } = useBackups();
const summary = ref<Summary | null>(null);
watch(overview, async () => { try { summary.value = await loadSummary(); } catch { /* The next look tries again. */ } }, { immediate: true });
const store = computed(() => overview.value!.store);
const orphans = computed(() => total(overview.value!.orphans, (o) => o.backups));

const sources = computed(() => summary.value!.sources);
const of = (...states: SourceState[]) => sources.value.filter((s) => states.includes(s.state));
const secured = computed(() => of('current', 'failed', 'overdue', 'waiting'));
/** The database "postgres" is made by the server itself and usually empty. */
const unsecured = computed(() => of('none').filter((s) => s.kind !== 'postgres' || s.database !== 'postgres'));
type Alert = { key: string; title: string; reason: string; action?: { label: string; run: () => unknown } };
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
const secure = (list: Source[], label = 'Jetzt sichern') => ({ label, run: () => act(() => call('POST', `/servers/${list[0]!.serverId}/backup`, { databases: list.map((s) => s.database) }), 'Backup eingereiht.') });
const sentence = (text: string) => (/[.!?…]$/.test(text) ? text : `${text}.`);

const broken = computed<Alert[]>(() => [
  ...overview.value!.servers.filter((s) => s.error).map((s): Alert => ({
    key: `server ${s.id}`, title: `Keine Verbindung zu ${s.name}`, reason: s.error!, action: { label: 'Neu versuchen', run: () => act(() => call('POST', `/servers/${s.id}/refresh`), 'Verbunden.') },
  })),
  ...grouped(of('failed'), (s) => s.message).map(({ key, group, first }): Alert => ({
    key: `failed ${key}`, title: `${group.length === 1 ? 'Backup' : 'Backups'} von ${names(group)} gescheitert`,
    reason: `${sentence(first.message ?? 'Der Grund ist nicht bekannt')} ${oldest(group)}`, action: secure(group, 'Erneut sichern'),
  })),
  ...grouped(of('overdue'), (s) => s.due).map(({ key, group, first }): Alert => ({
    key: `overdue ${key}`, title: `${group.length === 1 ? 'Backup' : 'Backups'} von ${names(group)} überfällig`, reason: `Fällig war ${when(first.due!)}. ${oldest(group)}`, action: secure(group),
  })),
  ...grouped(sources.value.filter((s) => s.proven === false)).map(({ key, group }): Alert => ({
    key: `probe ${key}`, title: `Probe-Restore von ${names(group)} gescheitert`, reason: 'Das neueste Backup ließ sich nicht wiederherstellen.', action: { label: 'Ansehen', run: () => router.push({ name: 'runs' }) },
  })),
  ...(store.value.free !== null && store.value.free < store.value.total! / 10 ? [{ key: 'store', title: 'Der Speicher wird knapp', reason: `Noch ${size(store.value.free)} von ${size(store.value.total!)} frei.` }] : []),
]);
const gaps = computed(() => grouped(unsecured.value).map(({ key, group, first }) => ({ key, title: group.length === 1 ? first.database : `${group.length} ${noun(group)}`, where: group.length === 1 ? `${noun(group)} auf ${first.server}` : `auf ${first.server}: ${names(group)}`, server: first.serverId })));
function openRules(serverId: number) {
  const server = overview.value!.servers.find((s) => s.id === serverId)!;
  dialog.open(RulesDialog, { title: `Regeln für ${server.name}`, size: 'l', closeOnBackdropClick: false }, { server });
}

/** A line for what a schedule secures on a server. */
const lines = computed(() => summary.value!.protection.map(({ serverId, scheduleId, days }) => {
  const group = sources.value.filter((s) => s.serverId === serverId && s.scheduleId === scheduleId);
  const lasts = group.map((s) => s.last).filter((l) => l !== null).sort();
  return {
    key: `${serverId} ${scheduleId}`, server: group[0]!.server, what: `${overview.value!.schedules.find((s) => s.id === scheduleId)?.name ?? ''}, ${group.length} ${noun(group)}`, days,
    last: lasts.length === group.length ? lasts[0]! : null, late: group.some((s) => s.state === 'failed' || s.state === 'overdue'), next: group[0]!.next,
  };
}).sort((a, b) => a.server.localeCompare(b.server, 'de') || a.what.localeCompare(b.what, 'de')));
const tone = (d: Day) => (d.failed ? 'failed' : d.ok ? 'ok' : '');
const told = (d: Day) => `${fullDay(d.date)}: ${[d.ok ? count(d.ok, 'Backup', 'Backups') : '', d.failed ? failures(d.failed) : ''].filter(Boolean).join(', ') || 'kein Backup'}`;
const inShort = (days: Day[]) => `Letzte ${days.length} Tage: an ${days.filter((d) => d.ok && !d.failed).length} gesichert, an ${days.filter((d) => d.failed).length} mit Fehler`;

const done = computed(() => total(summary.value!.timeline, (b) => b.databases.length));
const wrong = computed(() => total(summary.value!.timeline, (b) => b.failed.length));
const used = computed(() => (summary.value!.storage ? total(Object.values(summary.value!.storage), (n) => n) : null));
const parts = computed(() => {
  const { free, total: all } = store.value;
  const own = kinds.map((k) => ({ ...k, bytes: summary.value!.storage?.[k.key] ?? 0 })).filter((k) => k.bytes);
  return free === null || all === null ? own : [...own, { key: 'other', name: 'Anderes', color: 'color-mix(in srgb, var(--coar-border-neutral-secondary) 45%, transparent)', bytes: Math.max(0, all - free - (used.value ?? 0)) }];
});
const proven = computed(() => secured.value.filter((s) => s.proven).length);
const title = computed(() => new Date(summary.value!.now).toLocaleDateString('de', { timeZone: overview.value!.settings.timeZone, weekday: 'long', day: 'numeric', month: 'long' }));

async function backupAll() {
  const ids = [...new Set(summary.value!.protection.map((p) => p.scheduleId))];
  const sure = await dialog.confirm({ title: 'Alles jetzt sichern?', message: `${count(secured.value.length, 'Quelle wird', 'Quellen werden')} außer der Reihe gesichert. Die Zeitpläne laufen weiter wie gewohnt.`, confirmText: 'Jetzt sichern', cancelText: 'Abbrechen' }).result.catch(() => false);
  if (sure) await act(async () => { for (const id of ids) await call('POST', `/schedules/${id}/run`); }, 'Backups eingereiht.');
}
async function restoreSomething() {
  const choice = await dialog.open<Choice>(RestoreSourceDialog, { title: 'Was wiederherstellen?' }).result.catch(() => undefined);
  if (choice) await openBackups(choice.serverKey, choice.database);
}
const restorable = computed(() => overview.value!.orphans.length > 0 || sources.value.some((s) => s.last));
const addServer = () => dialog.open(ServerDialog, { title: 'Quelle hinzufügen' });
</script>

<template>
  <div v-if="!overview!.servers.length" class="page first">
    <div class="tight"><h1>Was soll gesichert werden?</h1><p class="muted">Zuerst einen PostgreSQL-Server oder einen S3-Speicher hinzufügen. Datenbanken und Buckets findet die App selbst.</p></div>
    <div><CoarButton icon-start="plus" @click="addServer">Quelle hinzufügen</CoarButton></div>
    <p v-if="orphans" class="muted">Im Backup-Ordner {{ orphans === 1 ? 'liegt' : 'liegen' }} schon {{ count(orphans, 'Backup', 'Backups') }} von früher. <CoarLink :to="{ name: 'databases' }">Ansehen</CoarLink></p>
  </div>
  <div v-else-if="summary" class="page">
    <div class="row">
      <div class="tight grow head"><h1>{{ title }}</h1><p class="muted">{{ secured.length ? `${of('current').length} von ${count(secured.length, 'gesicherten Quelle ist', 'gesicherten Quellen sind')} aktuell.` : 'Noch ist nichts gesichert.' }}</p></div>
      <CoarButton variant="secondary" icon-start="play" :disabled="!lines.length" @click="backupAll">Jetzt sichern</CoarButton>
      <CoarButton icon-start="archive-restore" :disabled="!restorable" @click="restoreSomething">Wiederherstellen</CoarButton>
    </div>
    <ul v-if="broken.length" class="alert" aria-label="Probleme">
      <li v-for="b in broken" :key="b.key">
        <CoarIcon name="triangle-alert" class="sign" />
        <div class="grow"><strong>{{ b.title }}</strong><p class="reason">{{ b.reason }}</p></div>
        <CoarButton v-if="b.action" variant="secondary" size="s" @click="b.action.run()">{{ b.action.label }}</CoarButton>
      </li>
    </ul>
    <section class="panel" aria-label="Letzte 24 Stunden">
      <header class="row"><h2 class="grow">Letzte 24 Stunden</h2><span v-if="done" class="muted small">{{ done - wrong }} von {{ count(done, 'Lauf', 'Läufen') }} ohne Fehler</span><CoarLink size="s" :to="{ name: 'runs' }">Alle Läufe</CoarLink></header>
      <div class="panel-body"><TimelineChart v-if="done" :batches="summary.timeline" :now="summary.now" /><p v-else class="muted">In dieser Zeit ist nichts gelaufen.</p></div>
    </section>
    <div class="wide">
      <section class="panel" aria-label="Schutz der Quellen">
        <header><h2>Schutz der Quellen</h2></header>
        <div v-if="lines.length" class="scroll">
          <CoarTable compact variant="plain">
            <thead><tr><th>Quelle</th><th>Letzte 30 Tage</th><th>Letzter guter Stand</th><th>Nächster Lauf</th></tr></thead>
            <tbody>
              <tr v-for="l in lines" :key="l.key">
                <td class="source"><strong>{{ l.server }}</strong><div class="muted small">{{ l.what }}</div></td>
                <td><div class="strand" role="img" :aria-label="inShort(l.days)"><i v-for="d in l.days" :key="d.date" :class="tone(d)" :title="told(d)" /></div></td>
                <td class="nowrap" :class="{ late: l.late }">{{ l.last ? when(l.last) : 'noch nicht alle' }}</td>
                <td class="nowrap">{{ l.next ? when(l.next) : '–' }}</td>
              </tr>
            </tbody>
          </CoarTable>
        </div>
        <p v-else class="panel-body muted">Noch sichert kein Zeitplan etwas.</p>
      </section>
      <div class="side">
        <section class="panel" aria-label="Speicher">
          <header><h2>Speicher</h2></header>
          <div class="panel-body">
            <div><p class="big">{{ used === null ? '–' : size(used) }}</p><p class="muted">Backups.{{ store.free === null ? '' : ` ${size(store.free)} sind noch frei.` }}</p></div>
            <div v-if="store.total" class="meter" role="img" :aria-label="parts.map((p) => `${p.name} ${size(p.bytes)}`).join(', ')"><i v-for="p in parts" :key="p.key" :title="`${p.name} ${size(p.bytes)}`" :style="{ width: `${(p.bytes / store.total) * 100}%`, background: p.color }" /></div>
            <p v-if="summary.perWeek" class="muted small">{{ growth(summary.perWeek, size) }}</p>
          </div>
        </section>
        <section v-if="secured.some((s) => s.last)" class="panel" aria-label="Probe-Restore">
          <header><h2>Wiederherstellbar?</h2></header>
          <div class="panel-body">
            <p v-if="proven">Das neueste Backup von <strong>{{ proven }} von {{ count(secured.length, 'Quelle', 'Quellen') }}</strong> hat den Probe-Restore bestanden.</p>
            <p v-else>Noch kein aktuelles Backup wurde geprobt.</p>
            <p v-if="summary.nextProbe" class="muted small">Nächster: {{ when(summary.nextProbe) }}</p>
            <CoarLink v-else :to="{ name: 'settings' }">Regelmäßig proben</CoarLink>
          </div>
        </section>
        <section v-if="gaps.length" class="panel" aria-label="Nicht gesichert">
          <header><h2>Nicht gesichert</h2></header>
          <ul class="gaps">
            <li v-for="g in gaps" :key="g.key"><div class="grow"><strong>{{ g.title }}</strong><p class="muted small reason">{{ g.where }}</p></div><CoarButton variant="secondary" size="s" icon-start="plus" @click="openRules(g.server)">Sichern</CoarButton></li>
          </ul>
        </section>
      </div>
    </div>
  </div>
</template>

<style scoped>
.first { max-width: 640px; margin-top: 10vh; }
.head { flex-basis: 220px; }
strong { font-weight: 600; }
ul { margin: 0; padding: 0; list-style: none; }
.reason { overflow-wrap: anywhere; }
.alert { border: 1px solid var(--status-failed); border-radius: var(--coar-card-radius, 8px); background: color-mix(in srgb, var(--status-failed) 12%, var(--coar-background-neutral-primary)); }
.alert li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; padding: 12px 16px; }
.alert li + li { border-top: 1px solid color-mix(in srgb, var(--status-failed) 30%, transparent); }
.sign.sign { align-self: flex-start; margin-top: 2px; color: var(--status-failed); }
.alert .grow { flex-basis: 200px; }
.panel > header { border-bottom: 1px solid var(--coar-border-neutral-tertiary); }
.panel-body { padding-top: 16px; }
.wide { display: grid; grid-template-columns: minmax(0, 2fr) minmax(0, 1fr); align-items: start; gap: 20px; }
.side { display: grid; gap: 16px; }
.source { min-width: 130px; }
.source strong { color: var(--coar-text-neutral-primary); }
.strand { display: flex; gap: 2px; max-width: 240px; }
.strand i { flex: 1; min-width: 3px; height: 18px; border-radius: 2px; background: var(--coar-background-neutral-tertiary); }
.strand .ok { background: var(--status-ok); }
.strand .failed { background: var(--status-failed); }
td.late.late { color: var(--coar-text-semantic-error-bold); font-weight: 600; }
.meter { display: flex; gap: 2px; height: 8px; border-radius: 4px; overflow: hidden; background: var(--coar-background-neutral-tertiary); }
.gaps li { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; padding: 12px 16px; }
.gaps li + li { border-top: 1px solid var(--coar-border-neutral-tertiary); }
.gaps .grow { flex-basis: 140px; }
@media (max-width: 1100px) { .wide { grid-template-columns: minmax(0, 1fr); } }
@media (max-width: 700px) { .panel > header h2 { flex-basis: 100%; } }
</style>
