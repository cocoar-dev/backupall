<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarNotice, CoarTable, CoarTag, useDialog } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { type Backup, call, type DatabaseRow, overview, type Server, useAction } from '../api';
import { count, describeTimes, size, when } from '../format';
import { useRemoval } from './backups';
import ChoiceDialog from './ChoiceDialog.vue';
import RulesDialog from './RulesDialog.vue';
import ServerDialog from './ServerDialog.vue';

const props = defineProps<{ server: Server; databases: DatabaseRow[] }>();
const emit = defineEmits<{ backups: [string]; restore: [Backup[]] }>();
const act = useAction();
const dialog = useDialog();
const removal = useRemoval();

const s3 = computed(() => props.server.kind === 's3');
const progress = (d: DatabaseRow) => { const r = running(d)!; return r.total ? `${r.done} von ${r.total}` : r.bytes ? size(r.bytes) : ''; };
const picked = ref(new Set<string>());
const selected = computed(() => props.databases.filter((d) => picked.value.has(d.name)));
const names = computed(() => selected.value.map((d) => d.name));
const present = computed(() => selected.value.filter((d) => !d.goneAt).map((d) => d.name));
const all = computed(() => props.databases.length > 0 && selected.value.length === props.databases.length);
function pick(name: string, on: boolean) {
  const next = new Set(picked.value);
  if (on) next.add(name); else next.delete(name);
  picked.value = next;
}
const pickAll = (on: boolean) => (picked.value = new Set(on ? props.databases.map((d) => d.name) : []));

const schedule = (id: number | null) => overview.value!.schedules.find((s) => s.id === id);
const pattern = (d: DatabaseRow) => props.server.rules.find((r) => r.id === d.ruleId)?.pattern;
const running = (d: DatabaseRow) => overview.value!.running.find((r) => r.serverId === props.server.id && r.database === d.name);
const hits = (ruleId: number) => props.server.databases.filter((d) => !d.goneAt && d.ruleId === ruleId).length;

const refreshing = ref(false);
async function reload() {
  refreshing.value = true;
  await act(() => call('POST', `/servers/${props.server.id}/refresh`));
  refreshing.value = false;
}
const editRules = () => dialog.open(RulesDialog, { title: `Regeln für ${props.server.name}`, size: 'l', closeOnBackdropClick: false }, { server: props.server });
const edit = () => dialog.open(ServerDialog, { title: props.server.name }, { server: props.server });
async function choose() {
  if (await dialog.open<boolean>(ChoiceDialog, { title: 'Zeitplan zuweisen' }, { serverId: props.server.id, databases: names.value }).result.catch(() => false)) pickAll(false);
}
async function set(body: { mode: string; paused?: boolean }, done: string) {
  if (await act(() => call('PUT', `/servers/${props.server.id}/choice`, { databases: names.value, paused: false, ...body }), done)) pickAll(false);
}
/** Pausing keeps the schedule a database has of its own. */
async function pause(paused: boolean) {
  const done = await act(async () => {
    for (const d of selected.value) await call('PUT', `/servers/${props.server.id}/choice`, { databases: [d.name], mode: d.mode, scheduleId: d.mode === 'include' ? d.scheduleId : null, paused });
  }, paused ? 'Pausiert.' : 'Läuft wieder.');
  if (done) pickAll(false);
}
async function backup() {
  if (await act(() => call('POST', `/servers/${props.server.id}/backup`, { databases: present.value }), 'Backup eingereiht.')) pickAll(false);
}
async function remove(rows: DatabaseRow[]) {
  if (await removal(props.server.key, rows)) for (const d of rows) pick(d.name, false);
}
</script>

<template>
  <section class="panel" :aria-label="server.name">
    <header class="stack head">
      <div class="row">
        <div class="grow"><h2>{{ server.name }}</h2><p class="muted small">{{ s3 ? `S3-Speicher, ${server.host}` : `${server.username}@${server.host}:${server.port}` }}</p></div>
        <CoarButton variant="secondary" size="s" icon-start="list-filter" @click="editRules">Regeln</CoarButton>
        <CoarButton variant="ghost" size="s" icon-start="refresh-cw" :loading="refreshing" @click="reload">Neu einlesen</CoarButton>
        <CoarButton variant="ghost" size="s" icon-start="pencil" :aria-label="`${server.name} bearbeiten`" @click="edit" />
      </div>
      <CoarNotice v-if="server.error" variant="error">{{ server.error }}</CoarNotice>
      <div v-if="server.rules.length" class="row small">
        <CoarTag v-for="rule in server.rules" :key="rule.id" size="s" :variant="rule.paused ? 'neutral' : 'accent'">{{ rule.pattern }} → {{ rule.paused ? 'pausiert' : schedule(rule.scheduleId)?.name }} · {{ hits(rule.id) }}</CoarTag>
      </div>
      <p v-else class="muted small">Noch keine Regel. Mit einer Regel wie <code>{{ s3 ? '*' : 'crm_*' }}</code> sind auch künftige {{ s3 ? 'Buckets' : 'Datenbanken' }} automatisch dabei.</p>
    </header>
    <div v-if="selected.length" class="over"><div class="bulk" role="toolbar" aria-label="Aktionen für die Auswahl">
      <strong>{{ selected.length }} ausgewählt</strong>
      <CoarButton v-if="present.length" size="s" icon-start="play" @click="backup">Jetzt sichern</CoarButton>
      <CoarButton v-else variant="danger" size="s" icon-start="trash-2" @click="remove(selected)">Entfernen…</CoarButton>
      <CoarButton variant="secondary" size="s" icon-start="calendar-clock" @click="choose">Zeitplan…</CoarButton>
      <CoarButton variant="secondary" size="s" @click="set({ mode: 'auto' }, 'Folgt wieder den Regeln.')">Nach Regeln</CoarButton>
      <CoarButton variant="secondary" size="s" icon-start="ban" @click="set({ mode: 'exclude' }, 'Ausgenommen.')">Ausnehmen</CoarButton>
      <CoarButton v-if="selected.some((d) => !d.paused)" variant="secondary" size="s" icon-start="pause" @click="pause(true)">Pausieren</CoarButton>
      <CoarButton v-if="selected.some((d) => d.paused)" variant="secondary" size="s" icon-start="play" @click="pause(false)">Fortsetzen</CoarButton>
      <CoarButton v-if="!s3" variant="secondary" size="s" icon-start="archive-restore" :disabled="!selected.every((d) => d.last)" @click="emit('restore', selected.map((d) => d.last!))">Wiederherstellen…</CoarButton>
    </div></div>
    <div class="scroll">
      <CoarTable compact variant="plain">
        <thead><tr>
          <th class="check"><CoarCheckbox size="s" :model-value="all" :indeterminate="selected.length > 0 && !all" label="Alle auswählen" @update:model-value="pickAll" /></th>
          <th>{{ s3 ? 'Bucket' : 'Datenbank' }}</th><th class="number">Größe</th><th>Gesichert durch</th><th>Letztes Backup</th><th>Nächstes</th><th><span class="visually-hidden">Aktionen</span></th>
        </tr></thead>
        <tbody>
          <tr v-for="d in databases" :key="d.name" :data-testid="`db-${d.name}`">
            <td class="check"><CoarCheckbox size="s" :model-value="picked.has(d.name)" :label="`${d.name} auswählen`" @update:model-value="(on: boolean) => pick(d.name, on)" /></td>
            <td class="name">{{ d.name }} <CoarTag v-if="d.goneAt" size="s" variant="warning">nicht mehr am Server</CoarTag></td>
            <td class="number nowrap">{{ d.size === null ? '–' : size(d.size) }}</td>
            <td>
              <span v-if="d.state === 'rule'">{{ schedule(d.scheduleId)?.name }} <span class="muted">· {{ pattern(d) }}</span></span>
              <span v-else-if="d.state === 'manual'">{{ schedule(d.scheduleId)?.name }} <span class="muted">· von Hand</span></span>
              <span v-else-if="d.state === 'excluded'" class="muted">ausgenommen</span>
              <CoarTag v-else-if="d.state === 'paused'" size="s">pausiert</CoarTag>
              <span v-else-if="d.name === 'postgres'" class="muted">Systemdatenbank</span>
              <CoarTag v-else-if="!d.goneAt" size="s" variant="warning">{{ d.last ? 'kein Zeitplan' : 'nicht gesichert' }}</CoarTag>
            </td>
            <td>
              <template v-if="running(d)"><CoarTag size="s" variant="info">{{ running(d)!.status === 'queued' ? 'wartet' : running(d)!.step }}</CoarTag> <span class="muted small">{{ progress(d) }}</span></template>
              <template v-else>
                <span v-if="d.last" class="nowrap">{{ when(d.last.createdAt) }} <span class="muted">· {{ d.last.bucket ? count(d.last.bucket.objects, 'Datei', 'Dateien') : size(d.last.size) }}</span></span>
                <span v-else class="muted">–</span>
                <div v-if="d.error" class="bad small error" :title="d.error">Letzter Versuch gescheitert: {{ d.error }}</div>
              </template>
            </td>
            <td class="nowrap muted" :title="d.nextRun ? describeTimes(schedule(d.scheduleId)!.times) : ''">{{ d.nextRun ? when(d.nextRun) : '–' }}</td>
            <td><div class="actions">
              <CoarButton v-if="d.backups" variant="ghost" size="s" @click="emit('backups', d.name)">{{ s3 ? count(d.backups, 'Stand', 'Stände') : count(d.backups, 'Backup', 'Backups') }}</CoarButton>
              <CoarButton v-if="d.goneAt" variant="ghost" size="s" icon-start="trash-2" :aria-label="`${d.name} entfernen`" @click="remove([d])" />
            </div></td>
          </tr>
        </tbody>
      </CoarTable>
    </div>
    <p v-if="!databases.length" class="muted none">Hier passt {{ s3 ? 'kein Bucket' : 'keine Datenbank' }} zur Anzeige.</p>
  </section>
</template>

<style scoped>
.head { gap: 10px; }
.head .grow { flex-basis: 200px; }
/* Lies over the head of the table, beside the box that selects all: nothing moves, and it stays in sight in a long list. */
.over { position: sticky; top: 0; z-index: 1; height: 0; }
.bulk { display: flex; align-items: center; gap: 8px; box-sizing: border-box; height: 48px; margin-left: 48px; padding: 0 16px 0 8px; overflow-x: auto; white-space: nowrap; border-radius: 6px 0 0 6px; background: var(--coar-background-accent-tertiary); }
.bulk > * { flex: none; }
.check { width: 36px; }
.number { text-align: right; }
.name { font-weight: 500; overflow-wrap: anywhere; min-width: 150px; }
.error { max-width: 340px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.none { padding: 12px 16px; }
</style>
