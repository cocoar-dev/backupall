<script setup lang="ts">
import { CoarButton, CoarNotice, CoarSegmentedControl, CoarTag, CoarTextInput, useDialog } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { type Backup, type DatabaseRow, overview, type Server } from '../api';
import BackupsDialog from '../components/BackupsDialog.vue';
import BucketFilesDialog from '../components/BucketFilesDialog.vue';
import RestoreDialog from '../components/RestoreDialog.vue';
import ServerDialog from '../components/ServerDialog.vue';
import ServerPanel from '../components/ServerPanel.vue';
import { count, size, when } from '../format';

const dialog = useDialog();
const search = ref('');
const filter = ref<'all' | 'open' | 'failed'>('all');
const data = computed(() => overview.value!);

/** The database "postgres" is made by the server itself and usually empty. */
const isGap = (d: DatabaseRow) => !d.goneAt && d.state === 'none' && d.name !== 'postgres';
const isFailed = (d: DatabaseRow) => !d.goneAt && d.error !== null;
const all = computed(() => data.value.servers.flatMap((s) => s.databases));
const filters = computed(() => [
  { value: 'all' as const, label: 'Alle' },
  { value: 'open' as const, label: `Nicht gesichert (${all.value.filter(isGap).length})` },
  { value: 'failed' as const, label: `Fehler (${all.value.filter(isFailed).length})` },
]);
const shown = (server: Server) => server.databases.filter((d) => d.name.toLowerCase().includes(search.value.trim().toLowerCase())
  && (filter.value === 'all' || (filter.value === 'open' ? isGap(d) : isFailed(d))));

const addServer = () => dialog.open(ServerDialog, { title: 'Quelle hinzufügen' });
const restore = (backups: Backup[]) => dialog.open(RestoreDialog, { title: 'Wiederherstellen', closeOnBackdropClick: false }, { backups });
async function openBackups(serverKey: string, database: string) {
  const chosen = await dialog.open<Backup>(BackupsDialog, { title: `Backups von ${database}`, size: 'xl' }, { serverKey, database }).result.catch(() => undefined);
  if (chosen?.bucket) dialog.open(BucketFilesDialog, { title: `${database}, Stand ${when(chosen.createdAt)}`, size: 'xl', closeOnBackdropClick: false }, { backup: chosen });
  else if (chosen) restore([chosen]);
}
</script>

<template>
  <div class="page">
    <div class="row">
      <h1 class="grow">Quellen</h1>
      <CoarButton icon-start="plus" @click="addServer">Quelle</CoarButton>
    </div>
    <div v-if="!data.servers.length" class="panel empty stack">
      <h2>Noch keine Quelle</h2>
      <p class="muted">Richte einen PostgreSQL-Server oder einen S3-Speicher ein. Datenbanken und Buckets findet die App selbst.</p>
      <div><CoarButton icon-start="plus" @click="addServer">Quelle hinzufügen</CoarButton></div>
    </div>
    <template v-else>
      <div class="row">
        <CoarTextInput v-model="search" class="search" placeholder="Datenbank oder Bucket suchen" clearable aria-label="Datenbank oder Bucket suchen" />
        <CoarSegmentedControl v-model="filter" :options="filters" aria-label="Anzeige" />
      </div>
      <ServerPanel v-for="server in data.servers" :key="server.id" :server="server" :databases="shown(server)" @backups="openBackups(server.key, $event)" @restore="restore" />
    </template>
    <section v-if="data.orphans.length" class="panel">
      <header class="tight"><h2>Nur noch als Backup</h2><p class="muted small">Zu diesen Backups ist keine Quelle mehr eingerichtet.</p></header>
      <ul>
        <li v-for="orphan in data.orphans" :key="`${orphan.serverKey}/${orphan.database}`" class="row">
          <strong>{{ orphan.database }}</strong><CoarTag size="s">{{ orphan.serverName }}</CoarTag>
          <span class="muted grow">{{ count(orphan.backups, 'Backup', 'Backups') }}, {{ size(orphan.backupSize) }}, zuletzt {{ when(orphan.last.createdAt) }}</span>
          <CoarButton variant="secondary" size="s" @click="openBackups(orphan.serverKey, orphan.database)">Backups</CoarButton>
        </li>
      </ul>
    </section>
    <CoarNotice v-if="filter !== 'all' && data.servers.every((s) => !shown(s).length)" variant="success">{{ filter === 'open' ? 'Alles ist gesichert oder bewusst ausgenommen.' : 'Kein Fehler beim letzten Backup.' }}</CoarNotice>
  </div>
</template>

<style scoped>
.search { width: min(280px, 100%); }
.empty { padding: 32px; }
ul { margin: 0; padding: 0; list-style: none; }
li { padding: 10px 16px; border-top: 1px solid var(--coar-border-neutral-tertiary); }
</style>
