<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarFormField, CoarIcon, CoarSelect, CoarSpinner, CoarTextInput, useDialog } from '@cocoar/vue-ui';
import { computed, reactive, ref, watch } from 'vue';
import { type Backup, call, download, overview, type RestoreCheck, useAction } from '../api';
import { when } from '../format';
import RestoreConfirmDialog from './RestoreConfirmDialog.vue';

/** Where databases go: beside what is there, in its place, or into a file. */
const props = defineProps<{ backups: Backup[] }>();
const emit = defineEmits<{ back: []; started: [number[]] }>();
const act = useAction();
const dialog = useDialog();
const many = computed(() => props.backups.length > 1);

const servers = computed(() => overview.value!.servers.filter((s) => s.kind === 'postgres'));
const target = ref<number | null>((servers.value.find((s) => s.key === props.backups[0]!.serverKey) ?? servers.value[0])?.id ?? null);
const server = computed(() => servers.value.find((s) => s.id === target.value));
const there = computed(() => (server.value?.databases ?? []).filter((d) => !d.goneAt && d.name !== 'postgres').map((d) => d.name));
const mode = ref<'new' | 'replace' | 'file'>(servers.value.length ? 'new' : 'file');
const modes = computed(() => [
  { value: 'new' as const, label: many.value ? 'Als neue Datenbanken' : 'Als neue Datenbank', text: 'Was schon da ist, bleibt, wie es ist. Gut zum Nachsehen und Vergleichen.', off: !servers.value.length },
  { value: 'replace' as const, label: many.value ? 'Bestehende ersetzen' : 'Eine bestehende ersetzen', text: 'Der jetzige Stand wird vorher gesichert. Getauscht wird erst, wenn alles eingespielt ist.', off: !there.value.length },
  ...(many.value ? [] : [{ value: 'file' as const, label: 'Als Datei herunterladen', text: 'Entschlüsselter Dump für pg_restore.', off: false }]),
]);

/** What was lost gets its own name back. Otherwise the day tells the two apart. */
const fresh = (b: Backup) => (there.value.includes(b.database) ? `${b.database.slice(0, 54)}_${b.createdAt.slice(0, 10).replaceAll('-', '')}` : b.database);
const same = (b: Backup) => (there.value.includes(b.database) ? b.database : null);
const items = reactive(props.backups.map((backup) => ({ backup, fresh: fresh(backup), replaced: same(backup), check: null as RestoreCheck | null, error: '' })));
watch(target, () => { for (const i of items) Object.assign(i, { fresh: fresh(i.backup), replaced: same(i.backup) }); });
const nameOf = (i: (typeof items)[number]) => (mode.value === 'replace' ? i.replaced ?? '' : i.fresh.trim());

const createRoles = ref(true);
const checking = ref(false);
const busy = ref(false);
let asked = 0;
let timer = 0;
async function check() {
  const mine = ++asked;
  await Promise.all(items.map(async (item) => {
    let found: RestoreCheck | null = null;
    let error = '';
    if (nameOf(item)) try { found = await call<RestoreCheck>('POST', '/restore/check', { backupId: item.backup.id, targetServerId: target.value, targetName: nameOf(item) }); } catch (e) { error = (e as Error).message; }
    if (mine === asked) Object.assign(item, { check: found, error });
  }));
  if (mine === asked) checking.value = false;
}
watch([target, mode, () => items.map(nameOf).join('\n')], () => {
  clearTimeout(timer);
  asked++;
  checking.value = mode.value !== 'file' && target.value !== null;
  if (checking.value) timer = window.setTimeout(check, 350);
}, { immediate: true });

const distinct = (lists: (string[] | undefined)[]) => [...new Set(lists.flatMap((l) => l ?? []))];
const roles = computed(() => distinct(items.map((i) => i.check?.missingRoles)));
const findings = computed(() => {
  const name = server.value?.name;
  const wrong = items.flatMap((i) => [
    ...(i.error ? [i.error] : []), ...(i.check?.problems ?? []),
    ...(!nameOf(i) ? [mode.value === 'replace' ? `Für ${i.backup.database} ist noch keine Datenbank gewählt.` : 'Der Name fehlt.'] : []),
    ...(mode.value === 'new' && i.check?.targetExists ? [`Auf ${name} gibt es „${nameOf(i)}“ schon.`] : []),
    ...(mode.value === 'replace' && i.check && !i.check.targetExists ? [`Auf ${name} gibt es „${nameOf(i)}“ nicht mehr.`] : []),
  ]);
  const twice = new Set(items.map(nameOf)).size < items.length;
  return { fits: distinct(items.map((i) => (i.check?.targetExists && mode.value === 'new' ? i.check.fits.filter((f) => !f.startsWith('Der Name')) : i.check?.fits))), wrong: [...new Set([...wrong, ...(twice ? ['Zwei Backups haben dasselbe Ziel.'] : [])])], notes: distinct(items.map((i) => i.check?.notes)) };
});
const ready = computed(() => !checking.value && target.value !== null && !findings.value.wrong.length && items.every((i) => i.check) && (!roles.value.length || createRoles.value));

async function start() {
  busy.value = true;
  const replace = mode.value === 'replace';
  // How many are connected now, not when the page was opened.
  if (replace) await check();
  const sure = !replace || (ready.value && (await dialog.open<boolean>(RestoreConfirmDialog, { title: many.value ? `${items.length} Datenbanken auf ${server.value!.name} ersetzen?` : `„${nameOf(items[0]!)}“ auf ${server.value!.name} ersetzen?`, closeOnBackdropClick: false }, { targets: items.map((i) => ({ name: nameOf(i), backup: i.backup, connections: i.check!.connections })) }).result.catch(() => false)));
  if (sure) await act(async () => {
    const { runs } = await call<{ runs: number[] }>('POST', '/restore', { items: items.map((i) => ({ backupId: i.backup.id, targetServerId: target.value, targetName: nameOf(i), overwrite: replace, createRoles: createRoles.value, confirmName: replace ? nameOf(i) : null })) });
    emit('started', runs);
  });
  busy.value = false;
}
const dump = () => download(`/api/backups/dump?id=${encodeURIComponent(props.backups[0]!.id)}`);
</script>

<template>
  <div class="sides">
    <div class="stack">
      <section class="panel body" role="radiogroup" aria-label="Wohin">
        <label v-for="m in modes" :key="m.value" class="choice" :class="{ on: mode === m.value, off: m.off }">
          <input v-model="mode" type="radio" name="mode" :value="m.value" :disabled="m.off" /><span><strong>{{ m.label }}</strong><span class="muted text">{{ m.text }}</span></span>
        </label>
      </section>
      <section v-if="mode !== 'file'" class="panel body">
        <CoarFormField v-if="many" label="Server"><CoarSelect v-model="target" :options="servers.map((s) => ({ value: s.id, label: s.name }))" /></CoarFormField>
        <div v-for="item in items" :key="item.backup.id" class="two" data-testid="restore-item">
          <CoarFormField v-if="!many" label="Server"><CoarSelect v-model="target" :options="servers.map((s) => ({ value: s.id, label: s.name }))" /></CoarFormField>
          <div v-else class="tight"><strong>{{ item.backup.database }}</strong><span class="muted small">{{ when(item.backup.createdAt) }}</span></div>
          <CoarFormField v-if="mode === 'new'" label="Name der neuen Datenbank"><CoarTextInput v-model="item.fresh" /></CoarFormField>
          <CoarFormField v-else label="Wird ersetzt"><CoarSelect v-model="item.replaced" :options="there.map((name) => ({ value: name, label: name }))" searchable placeholder="Auswählen" /></CoarFormField>
        </div>
      </section>
    </div>
    <section v-if="mode === 'file'" class="panel" aria-label="So geht es weiter">
      <header><h2>So geht es weiter</h2></header>
      <div class="body"><p>Die Datei ist nicht mehr verschlüsselt. Einspielen mit den Werkzeugen von PostgreSQL {{ backups[0]!.version }} oder neuer:</p><p class="mono">createdb --template=template0 &lt;name&gt;<br />pg_restore --dbname=&lt;name&gt; &lt;datei&gt;</p><p class="muted small">Rollen und ihre Passwörter sind nicht dabei.</p></div>
    </section>
    <section v-else class="panel" aria-label="Passt das Ziel?" aria-live="polite">
      <header class="row"><h2 class="grow">Passt das Ziel?</h2><CoarSpinner v-if="checking" size="s" /></header>
      <div class="body" :class="{ old: checking }">
        <ul>
          <li v-for="text in findings.wrong" :key="text"><CoarIcon name="circle-x" class="wrong" /><span>{{ text }}</span></li>
          <li v-for="text in findings.fits" :key="text"><CoarIcon name="check" class="right" /><span>{{ text }}</span></li>
          <li v-for="text in findings.notes" :key="text"><CoarIcon name="triangle-alert" /><span>{{ text }}</span></li>
        </ul>
        <CoarCheckbox v-if="roles.length" v-model="createRoles" :label="`Fehlende Rollen anlegen: ${roles.join(', ')}`" />
      </div>
    </section>
  </div>
  <div class="row">
    <CoarButton variant="secondary" @click="emit('back')">Zurück</CoarButton><span class="grow" />
    <CoarButton v-if="mode === 'file'" icon-start="download" @click="dump">Herunterladen</CoarButton>
    <CoarButton v-else-if="mode === 'new'" :disabled="!ready" :loading="busy" @click="start">{{ many ? 'Als neue Datenbanken einspielen' : 'Als neue Datenbank einspielen' }}</CoarButton>
    <CoarButton v-else :disabled="!ready" :loading="busy" @click="start">Weiter zum Ersetzen</CoarButton>
  </div>
</template>

<style scoped>
.sides { display: grid; grid-template-columns: minmax(0, 2fr) minmax(0, 1fr); align-items: start; gap: 20px; }
.body { display: grid; gap: 14px; padding: 16px; }
.panel > header { border-bottom: 1px solid var(--coar-border-neutral-tertiary); }
.choice { display: flex; align-items: flex-start; gap: 11px; padding: 12px 14px; border: 1px solid var(--coar-border-neutral-secondary); border-radius: 8px; cursor: pointer; }
.choice.on { border-color: var(--series-1); background: var(--coar-background-accent-tertiary); }
.choice.off { opacity: 0.55; cursor: default; }
.choice input { flex: none; width: 16px; height: 16px; margin: 3px 0 0; accent-color: var(--series-1); }
.choice:focus-within:has(:focus-visible) { outline: 2px solid var(--coar-focus-color); outline-offset: 2px; }
.text { display: block; margin-top: 2px; }
strong { font-weight: 600; }
ul { display: grid; gap: 12px; margin: 0; padding: 0; list-style: none; }
li { display: flex; gap: 10px; overflow-wrap: anywhere; }
li > :first-child { flex: none; margin-top: 2px; }
.right.right { color: var(--status-ok); }
.wrong.wrong { color: var(--status-failed); }
.old { opacity: 0.55; }
@media (max-width: 1000px) { .sides { grid-template-columns: minmax(0, 1fr); } }
</style>
