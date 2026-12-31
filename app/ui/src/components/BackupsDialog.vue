<script setup lang="ts">
import { CoarButton, CoarSpinner, CoarTable, CoarTag, useDialog } from '@cocoar/vue-ui';
import { ref, watch } from 'vue';
import { type Backup, call, overview, useAction } from '../api';
import { count, size, triggers, when } from '../format';

const props = defineProps<{ serverKey: string; database: string; close: (restore?: Backup) => void }>();
const act = useAction();
const dialog = useDialog();
const backups = ref<Backup[] | null>(null);
const load = async () => { backups.value = await call<Backup[]>('GET', `/backups?server=${encodeURIComponent(props.serverKey)}&database=${encodeURIComponent(props.database)}`); };
watch(() => overview.value?.running.length, () => void act(load), { immediate: true });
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
      <thead><tr><th>Stand</th><th>Größe</th><th>Anlass</th><th>Probe-Restore</th><th><span class="visually-hidden">Aktionen</span></th></tr></thead>
      <tbody>
        <tr v-for="backup in backups" :key="backup.id">
          <td class="nowrap">{{ when(backup.createdAt) }}<div class="muted small">PostgreSQL {{ backup.version }}, {{ count(backup.tables, 'Tabelle', 'Tabellen') }}</div></td>
          <td class="nowrap">{{ size(backup.size) }}<div class="muted small">aus {{ size(backup.databaseSize) }}</div></td>
          <td>{{ triggers[backup.trigger] ?? backup.trigger }}</td>
          <td>
            <CoarTag v-if="probing(backup.id)" size="s" variant="info">läuft</CoarTag>
            <CoarTag v-else-if="backup.probe" size="s" :variant="backup.probe.ok ? 'success' : 'error'" :title="backup.probe.message">{{ backup.probe.ok ? 'geprüft' : 'gescheitert' }}</CoarTag>
            <CoarButton v-else variant="tertiary" size="xs" @click="act(() => call('POST', '/backups/probe', { id: backup.id }), 'Probe eingereiht.')">Jetzt proben</CoarButton>
          </td>
          <td><div class="actions">
            <CoarButton variant="secondary" size="s" icon-start="archive-restore" @click="close(backup)">Wiederherstellen</CoarButton>
            <CoarButton variant="ghost" size="s" icon-start="trash-2" aria-label="Löschen" @click="remove(backup)" />
          </div></td>
        </tr>
      </tbody>
    </CoarTable>
  </div>
</template>
