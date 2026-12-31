<script setup lang="ts">
import { CoarButton, CoarSpinner, CoarTable, CoarTag, useDialog } from '@cocoar/vue-ui';
import { ref, watch } from 'vue';
import { type Backup, type BucketFacts, call, overview, useAction } from '../api';
import { count, size, triggers, when } from '../format';

const props = defineProps<{ serverKey: string; database: string; close: (restore?: Backup) => void }>();
const act = useAction();
const dialog = useDialog();
const backups = ref<Backup[] | null>(null);
const load = async () => { backups.value = await call<Backup[]>('GET', `/backups?server=${encodeURIComponent(props.serverKey)}&database=${encodeURIComponent(props.database)}`); };
// Not only when something begins or ends: a quick trial is over before anybody sees it run.
watch(overview, async () => { try { await load(); } catch { /* The next look tries again. */ } }, { immediate: true });
const changes = (b: BucketFacts) => [[b.added, 'neu'], [b.changed, 'geändert'], [b.removed, 'gelöscht']].filter(([n]) => n).map(([n, what]) => `${n} ${what}`).join(', ') || 'nichts geändert';
const probing = (id: string) => overview.value?.running.some((r) => r.kind === 'probe' && r.backupId === id);

async function remove(backup: Backup) {
  const sure = await dialog.confirm({ title: 'Backup löschen?', message: `Der Stand von ${when(backup.createdAt)} ist danach endgültig weg.`, confirmText: 'Löschen', cancelText: 'Abbrechen', confirmVariant: 'danger' }).result.catch(() => false);
  if (sure) await act(async () => { await call('POST', '/backups/delete', { id: backup.id }); await load(); }, 'Backup gelöscht.');
}
</script>

<template>
  <CoarSpinner v-if="!backups" />
  <p v-else-if="!backups.length" class="muted">Noch kein Backup.</p>
  <div v-else class="scroll">
    <CoarTable compact variant="plain">
      <thead><tr><th>Stand</th><th>Größe</th><th>Anlass</th><th>Probe</th><th><span class="visually-hidden">Aktionen</span></th></tr></thead>
      <tbody>
        <tr v-for="backup in backups" :key="backup.id">
          <td class="nowrap">{{ when(backup.createdAt) }}<div v-if="backup.bucket" class="muted small">{{ count(backup.bucket.objects, 'Datei', 'Dateien') }}, {{ changes(backup.bucket) }}</div><div v-else class="muted small">PostgreSQL {{ backup.version }}, {{ count(backup.tables ?? 0, 'Tabelle', 'Tabellen') }}</div>
            <CoarTag v-if="backup.bucket?.missing.length" size="s" variant="warning" :title="backup.bucket.missing.join('\n')">{{ count(backup.bucket.missing.length, 'Datei fehlt', 'Dateien fehlen') }}</CoarTag></td>
          <td class="nowrap"><template v-if="backup.bucket">{{ size(backup.bucket.size) }}<div class="muted small">neu belegt {{ size(backup.size) }}</div></template><template v-else>{{ size(backup.size) }}<div class="muted small">aus {{ size(backup.databaseSize) }}</div></template></td>
          <td>{{ triggers[backup.trigger] ?? backup.trigger }}</td>
          <td>
            <CoarTag v-if="probing(backup.id)" size="s" variant="info">läuft</CoarTag>
            <CoarTag v-else-if="backup.probe" size="s" :variant="backup.probe.ok ? 'success' : 'error'" :title="backup.probe.message">{{ backup.probe.ok ? 'geprüft' : 'gescheitert' }}</CoarTag>
            <CoarButton v-else variant="tertiary" size="xs" @click="act(() => call('POST', '/backups/probe', { id: backup.id }), 'Probe eingereiht.')">Jetzt proben</CoarButton>
          </td>
          <td><div class="actions">
            <CoarButton variant="secondary" size="s" :icon-start="backup.bucket ? 'folder-open' : 'archive-restore'" @click="close(backup)">{{ backup.bucket ? 'Dateien' : 'Wiederherstellen' }}</CoarButton>
            <CoarButton variant="ghost" size="s" icon-start="trash-2" aria-label="Löschen" @click="remove(backup)" />
          </div></td>
        </tr>
      </tbody>
    </CoarTable>
  </div>
</template>
