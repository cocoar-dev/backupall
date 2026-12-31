<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarDialogFooter, CoarFormField, CoarNotice, CoarSegmentedControl, CoarSelect, CoarSpinner, CoarTable, CoarTextInput } from '@cocoar/vue-ui';
import { computed, reactive, ref, watch } from 'vue';
import { type Backup, type BucketFile, type BucketFolder, call, overview, useAction } from '../api';
import { count, size, when } from '../format';

/** Looks into a state of a bucket, and downloads from it or puts files back. */
const props = defineProps<{ backup: Backup; close: (started?: boolean) => void }>();
const act = useAction();
const prefix = ref('');
const search = ref('');
const content = ref<{ folders: BucketFolder[]; files: BucketFile[]; more: number } | null>(null);
const problem = ref('');
const id = encodeURIComponent(props.backup.id);

let asked = 0;
let timer = 0;
async function load() {
  const mine = ++asked;
  try {
    const found = await call<NonNullable<typeof content.value>>('GET', `/bucket/objects?id=${id}&prefix=${encodeURIComponent(prefix.value)}&search=${encodeURIComponent(search.value)}`);
    if (mine === asked) { content.value = found; problem.value = ''; }
  } catch (e) { if (mine === asked) problem.value = (e as Error).message; }
}
watch(prefix, load, { immediate: true });
watch(search, () => { clearTimeout(timer); timer = window.setTimeout(load, 250); });
const crumbs = computed(() => prefix.value.split('/').slice(0, -1).map((name, i, all) => ({ name, key: `${all.slice(0, i + 1).join('/')}/` })));
function open(key: string) { search.value = ''; prefix.value = key; }
const short = (key: string) => key.slice(prefix.value.length).replace(/\/$/, '') || key;

const picked = ref(new Map<string, { objects: number; size: number }>());
/** A folder that is chosen brings along what is in it. */
const within = (key: string) => [...picked.value.keys()].some((k) => k !== key && k.endsWith('/') && key.startsWith(k));
function pick(key: string, on: boolean, what: { objects?: number; size: number }) {
  const next = new Map(picked.value);
  if (on) {
    if (key.endsWith('/')) for (const k of [...next.keys()]) if (k.startsWith(key)) next.delete(k);
    next.set(key, { objects: what.objects ?? 1, size: what.size });
  } else next.delete(key);
  picked.value = next;
}
const chosen = computed(() => (picked.value.size ? [...picked.value.values()].reduce((sum, p) => ({ objects: sum.objects + p.objects, size: sum.size + p.size }), { objects: 0, size: 0 }) : props.backup.bucket!));
const what = computed(() => `${picked.value.size ? '' : 'Alles, '}${count(chosen.value.objects, 'Datei', 'Dateien')}, ${size(chosen.value.size)}`);
const file = (key: string) => `/api/bucket/file?id=${id}&key=${encodeURIComponent(key)}`;
const keys = computed(() => [...picked.value.keys()]);
const zip = computed(() => `/api/bucket/zip?id=${id}${keys.value.map((k) => `&select=${encodeURIComponent(k)}`).join('')}`);

function download(url: string) {
  const link = document.createElement('a');
  link.href = url;
  link.download = '';
  link.click();
}

const servers = computed(() => overview.value!.servers.filter((s) => s.kind === 's3'));
const putting = ref(false);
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
  const body = { backupId: props.backup.id, targetServerId: form.server, bucket: form.bucket.trim(), prefix: form.place === 'folder' ? `${folder}/` : '', selection: keys.value, overwrite: overwrites.value, confirmName: form.confirm };
  if (await act(() => call('POST', '/bucket/restore', body), 'Dateien werden zurückgelegt. Den Fortschritt siehst du im Verlauf.')) props.close(true);
  busy.value = false;
}
</script>

<template>
  <div v-if="putting" class="stack">
    <p><strong>{{ what }}</strong> <span class="muted">aus dem Stand {{ when(backup.createdAt) }}</span></p>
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
    <CoarDialogFooter>
      <CoarButton variant="secondary" @click="putting = false">Zurück</CoarButton>
      <CoarButton :variant="overwrites ? 'danger' : 'primary'" :disabled="!ready" :loading="busy" @click="start">{{ overwrites ? 'Überschreiben' : 'Zurücklegen' }}</CoarButton>
    </CoarDialogFooter>
  </div>
  <div v-else class="stack">
    <div class="row">
      <nav class="row grow crumbs" aria-label="Ordner">
        <button type="button" :disabled="!prefix" @click="open('')">{{ backup.database }}</button>
        <template v-for="crumb in crumbs" :key="crumb.key"><span class="muted">/</span><button type="button" :disabled="crumb.key === prefix" @click="open(crumb.key)">{{ crumb.name || '(ohne Namen)' }}</button></template>
      </nav>
      <CoarTextInput v-model="search" class="search" placeholder="Hier und darunter suchen" clearable aria-label="Hier und darunter suchen" />
    </div>
    <CoarNotice v-if="backup.bucket?.missing.length" variant="warning">Diesem Stand fehlen Dateien, die der Server nicht lesen konnte: {{ backup.bucket.missing.join(', ') }}</CoarNotice>
    <CoarNotice v-if="problem" variant="error">{{ problem }}</CoarNotice>
    <CoarSpinner v-else-if="!content" />
    <div v-else class="scroll list">
      <CoarTable compact variant="plain">
        <thead><tr><th class="check"><span class="visually-hidden">Auswahl</span></th><th>Name</th><th class="number">Größe</th><th>Geändert</th><th><span class="visually-hidden">Aktionen</span></th></tr></thead>
        <tbody>
          <tr v-for="folder in content.folders" :key="folder.key">
            <td class="check"><CoarCheckbox size="s" :model-value="picked.has(folder.key) || within(folder.key)" :disabled="within(folder.key)" :label="`${short(folder.key)} auswählen`" @update:model-value="(on: boolean) => pick(folder.key, on, folder)" /></td>
            <td class="name"><button type="button" class="folder" @click="open(folder.key)">{{ short(folder.key) }}/</button> <span class="muted small">{{ count(folder.objects, 'Datei', 'Dateien') }}</span></td>
            <td class="number nowrap">{{ size(folder.size) }}</td><td class="nowrap muted">{{ when(folder.lastModified) }}</td><td />
          </tr>
          <tr v-for="f in content.files" :key="f.key">
            <td class="check"><CoarCheckbox size="s" :model-value="picked.has(f.key) || within(f.key)" :disabled="within(f.key)" :label="`${short(f.key)} auswählen`" @update:model-value="(on: boolean) => pick(f.key, on, f)" /></td>
            <td class="name">{{ short(f.key) }}</td>
            <td class="number nowrap">{{ size(f.size) }}</td><td class="nowrap muted">{{ when(f.lastModified) }}</td>
            <td><div class="actions"><CoarButton variant="ghost" size="s" icon-start="download" :aria-label="`${short(f.key)} herunterladen`" @click="download(file(f.key))" /></div></td>
          </tr>
        </tbody>
      </CoarTable>
      <p v-if="!content.folders.length && !content.files.length" class="muted none">{{ search ? 'Nichts gefunden.' : 'Hier ist nichts.' }}</p>
      <p v-if="content.more" class="muted none">{{ content.more }} weitere werden nicht angezeigt. Die Suche grenzt ein.</p>
    </div>
    <CoarDialogFooter class="foot">
      <span class="muted grow">{{ what }}</span>
      <CoarButton v-if="picked.size" variant="ghost" @click="picked = new Map()">Auswahl aufheben</CoarButton>
      <CoarButton variant="secondary" icon-start="download" @click="download(zip)">Als ZIP</CoarButton>
      <CoarButton icon-start="archive-restore" :disabled="!servers.length" @click="putting = true">Zurücklegen…</CoarButton>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.crumbs { gap: 4px; font-weight: 500; }
.crumbs button, .folder { padding: 2px 4px; border: 0; border-radius: 4px; background: none; color: var(--coar-text-accent-primary, var(--coar-text-neutral-primary)); font: inherit; cursor: pointer; text-align: left; overflow-wrap: anywhere; }
.crumbs button:disabled { color: inherit; cursor: default; }
.crumbs button:not(:disabled):hover, .folder:hover { text-decoration: underline; }
.search { width: min(260px, 100%); }
.list { max-height: min(52vh, 560px); overflow: auto; }
.check { width: 36px; }
.number { text-align: right; }
.name { overflow-wrap: anywhere; min-width: 160px; }
.none { padding: 12px 4px; }
.foot { flex-wrap: wrap; }
.foot .grow, .crumbs { flex-basis: 180px; }
</style>
