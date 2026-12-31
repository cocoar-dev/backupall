<script setup lang="ts">
import { CoarButton, CoarCheckbox, CoarDialogFooter, CoarFormField, CoarNotice, CoarSelect, CoarTextInput } from '@cocoar/vue-ui';
import { computed, reactive, ref, watch } from 'vue';
import { type Backup, call, overview, type RestoreCheck, useAction } from '../api';
import { when } from '../format';

const props = defineProps<{ backups: Backup[]; close: (started?: boolean) => void }>();
const act = useAction();
const servers = computed(() => overview.value!.servers.filter((s) => s.kind === 'postgres').map((s) => ({ value: s.id, label: s.name })));
const target = ref<number | null>(overview.value!.servers.find((s) => s.key === props.backups[0]!.serverKey)?.id ?? servers.value[0]?.value ?? null);
const stamp = (iso: string) => iso.slice(0, 10).replaceAll('-', '');
const items = reactive(props.backups.map((backup) => ({ backup, name: `${backup.database}_${stamp(backup.createdAt)}`.slice(0, 63), confirm: '', check: null as RestoreCheck | null, error: '' })));
const createRoles = ref(true);
const checking = ref(false);
const busy = ref(false);

let asked = 0;
let timer = 0;
watch([target, () => items.map((i) => i.name).join('\n')], () => {
  const mine = ++asked;
  checking.value = true;
  clearTimeout(timer);
  timer = window.setTimeout(async () => {
    await Promise.all(items.map(async (item) => {
      let check: RestoreCheck | null = null;
      let error = '';
      try { check = await call<RestoreCheck>('POST', '/restore/check', { backupId: item.backup.id, targetServerId: target.value, targetName: item.name }); } catch (e) { error = (e as Error).message; }
      if (mine === asked) Object.assign(item, { check, error });
    }));
    if (mine === asked) checking.value = false;
  }, 350);
}, { immediate: true });

const roles = computed(() => [...new Set(items.flatMap((i) => i.check?.missingRoles ?? []))]);
const notes = computed(() => [...new Set(items.flatMap((i) => i.check?.notes ?? []))]);
const overwrites = computed(() => items.some((i) => i.check?.targetExists));
const ready = computed(() => !checking.value && target.value !== null && (roles.value.length === 0 || createRoles.value)
  && items.every((i) => i.check && !i.check.problems.length && (!i.check.targetExists || i.confirm === i.name)));

async function start() {
  busy.value = true;
  const body = { items: items.map((i) => ({ backupId: i.backup.id, targetServerId: target.value, targetName: i.name, overwrite: i.check!.targetExists, createRoles: createRoles.value, confirmName: i.confirm })) };
  if (await act(() => call('POST', '/restore', body), 'Restore gestartet. Den Fortschritt siehst du im Verlauf.')) props.close(true);
  busy.value = false;
}
</script>

<template>
  <div class="stack">
    <CoarFormField label="Zielserver"><CoarSelect v-model="target" :options="servers" /></CoarFormField>
    <div v-for="item in items" :key="item.backup.id" class="stack item" data-testid="restore-item">
      <CoarFormField :label="`Zieldatenbank für ${item.backup.database}, Stand ${when(item.backup.createdAt)}`"><CoarTextInput v-model="item.name" /></CoarFormField>
      <CoarNotice v-if="item.error" variant="error">{{ item.error }}</CoarNotice>
      <CoarNotice v-for="problem in item.check?.problems" :key="problem" variant="error">{{ problem }}</CoarNotice>
      <template v-if="item.check?.targetExists">
        <CoarNotice variant="warning">„{{ item.name }}“ gibt es schon und wird ersetzt. Der jetzige Stand wird vorher gesichert.</CoarNotice>
        <CoarFormField :label="`Zum Überschreiben „${item.name}“ eintippen`"><CoarTextInput v-model="item.confirm" /></CoarFormField>
      </template>
    </div>
    <CoarCheckbox v-if="roles.length" v-model="createRoles" :label="`Fehlende Rollen anlegen: ${roles.join(', ')}`" />
    <CoarNotice v-for="note in notes" :key="note" variant="info">{{ note }}</CoarNotice>
    <CoarDialogFooter>
      <CoarButton variant="secondary" @click="close()">Abbrechen</CoarButton>
      <CoarButton :variant="overwrites ? 'danger' : 'primary'" :disabled="!ready" :loading="busy" @click="start">{{ overwrites ? 'Überschreiben' : 'Wiederherstellen' }}</CoarButton>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.item { gap: 8px; }
</style>
