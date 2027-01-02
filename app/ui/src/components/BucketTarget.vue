<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarFormField, CoarNotice, CoarSegmentedControl, CoarSelect, CoarTextInput } from '@cocoar/vue-ui';
import { computed, reactive, ref } from 'vue';
import { type Backup, call, overview, useAction } from '../api';

/** Where files of a state go. Nothing in a bucket is ever deleted. */
const props = defineProps<{ backup: Backup; keys: string[]; what: string }>();
const emit = defineEmits<{ back: []; started: [number[]] }>();
const act = useAction();

const servers = computed(() => overview.value!.servers.filter((s) => s.kind === 's3'));
const busy = ref(false);
const form = reactive({
  server: (servers.value.find((s) => s.key === props.backup.serverKey) ?? servers.value[0])?.id ?? null, bucket: props.backup.database,
  place: 'folder' as 'folder' | 'original', folder: `restore-${new Date().toISOString().slice(0, 10)}/`, overwrite: false, confirm: '',
});
const exists = computed(() => servers.value.find((s) => s.id === form.server)?.databases.some((d) => d.name === form.bucket.trim() && !d.goneAt));
const overwrites = computed(() => form.place === 'original' && form.overwrite && exists.value);
const ready = computed(() => form.server !== null && form.bucket.trim() !== '' && (form.place === 'original' || form.folder.trim() !== '') && (!overwrites.value || form.confirm === form.bucket.trim()));
async function start() {
  busy.value = true;
  const folder = form.folder.trim().replace(/^\/+|\/+$/g, '');
  const body = { backupId: props.backup.id, targetServerId: form.server, bucket: form.bucket.trim(), prefix: form.place === 'folder' ? `${folder}/` : '', selection: props.keys, overwrite: overwrites.value, confirmName: form.confirm };
  await act(async () => emit('started', (await call<{ runs: number[] }>('POST', '/bucket/restore', body)).runs));
  busy.value = false;
}
</script>

<template>
  <section class="panel body">
    <p><strong>{{ what }}</strong></p>
    <div class="two">
      <CoarFormField label="S3-Speicher"><CoarSelect v-model="form.server" :options="servers.map((s) => ({ value: s.id, label: s.name }))" /></CoarFormField>
      <CoarFormField label="Bucket" :hint="exists ? '' : 'Den gibt es noch nicht, er wird angelegt.'"><CoarTextInput v-model="form.bucket" /></CoarFormField>
    </div>
    <CoarSegmentedControl v-model="form.place" :options="[{ value: 'folder', label: 'In einen eigenen Ordner' }, { value: 'original', label: 'An den ursprünglichen Ort' }]" aria-label="Ort" />
    <CoarFormField v-if="form.place === 'folder'" label="Ordner im Bucket" hint="Was im Bucket liegt, bleibt unberührt."><CoarTextInput v-model="form.folder" /></CoarFormField>
    <template v-else>
      <CoarNotice variant="info">Fehlende Dateien werden ergänzt. Dateien, die seither dazugekommen sind, bleiben.</CoarNotice>
      <CoarCheckbox v-if="exists" v-model="form.overwrite" label="Dateien ersetzen, die inzwischen anders sind" />
      <template v-if="overwrites">
        <CoarNotice variant="warning">Geänderte Dateien werden durch den alten Stand ersetzt. Der jetzige Stand des Buckets wird vorher gesichert.</CoarNotice>
        <CoarFormField :label="`Zum Überschreiben „${form.bucket.trim()}“ eintippen`"><CoarTextInput v-model="form.confirm" /></CoarFormField>
      </template>
    </template>
  </section>
  <div class="row">
    <CoarButton variant="secondary" @click="emit('back')">Zurück</CoarButton><span class="grow" />
    <CoarButton :variant="overwrites ? 'danger' : 'primary'" :disabled="!ready" :loading="busy" @click="start">{{ overwrites ? 'Überschreiben' : 'Zurücklegen' }}</CoarButton>
  </div>
</template>

<style scoped>
.body { display: grid; gap: 16px; padding: 16px; }
</style>
