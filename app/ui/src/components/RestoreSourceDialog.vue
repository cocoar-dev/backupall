<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarSelect } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { overview } from '../api';

export type Choice = { serverKey: string; database: string };
const props = defineProps<{ close: (choice?: Choice) => void }>();
/** Also what has backups but is no longer set up: a restore needs it most. */
const choices = computed(() => [
  ...overview.value!.servers.flatMap((s) => s.databases.filter((d) => d.backups).map((d) => ({ serverKey: s.key, server: s.name, database: d.name }))),
  ...overview.value!.orphans.map((o) => ({ serverKey: o.serverKey, server: o.serverName, database: o.database })),
]);
const options = computed(() => choices.value.map((c, value) => ({ value, label: `${c.database} (${c.server})` })));
const chosen = ref<number | null>(null);
</script>

<template>
  <div class="stack">
    <CoarFormField label="Datenbank oder Bucket"><CoarSelect v-model="chosen" :options="options" placeholder="Auswählen" searchable /></CoarFormField>
    <CoarDialogFooter>
      <CoarButton variant="secondary" @click="props.close()">Abbrechen</CoarButton>
      <CoarButton :disabled="chosen === null" @click="props.close(choices[chosen!])">Weiter</CoarButton>
    </CoarDialogFooter>
  </div>
</template>
