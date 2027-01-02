<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarNotice, CoarSpinner, CoarTable, CoarTextInput } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { type Backup, type BucketFile, type BucketFolder, call, download } from '../api';
import { count, size, when } from '../format';

export type Picked = Map<string, { objects: number; size: number }>;

/** Looks into a state of a bucket and lets files and folders be chosen. */
const props = defineProps<{ backup: Backup }>();
const picked = defineModel<Picked>({ required: true });
const prefix = ref('');
const search = ref('');
const content = ref<{ folders: BucketFolder[]; files: BucketFile[]; more: number } | null>(null);
const problem = ref('');
const id = computed(() => encodeURIComponent(props.backup.id));

let asked = 0;
let timer = 0;
async function load() {
  const mine = ++asked;
  try {
    const found = await call<NonNullable<typeof content.value>>('GET', `/bucket/objects?id=${id.value}&prefix=${encodeURIComponent(prefix.value)}&search=${encodeURIComponent(search.value)}`);
    if (mine === asked) { content.value = found; problem.value = ''; }
  } catch (e) { if (mine === asked) problem.value = (e as Error).message; }
}
watch([prefix, id], load, { immediate: true });
watch(search, () => { clearTimeout(timer); timer = window.setTimeout(load, 250); });
const crumbs = computed(() => prefix.value.split('/').slice(0, -1).map((name, i, all) => ({ name, key: `${all.slice(0, i + 1).join('/')}/` })));
function open(key: string) { search.value = ''; prefix.value = key; }
const short = (key: string) => key.slice(prefix.value.length).replace(/\/$/, '') || key;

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
const file = (key: string) => `/api/bucket/file?id=${id.value}&key=${encodeURIComponent(key)}`;
</script>

<template>
  <div class="stack">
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
.crumbs { flex-basis: 180px; }
</style>
