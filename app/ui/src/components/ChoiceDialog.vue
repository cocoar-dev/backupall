<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarSelect } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { call, overview, useAction } from '../api';

const props = defineProps<{ serverId: number; databases: string[]; close: (saved?: boolean) => void }>();
const act = useAction();
const schedules = computed(() => overview.value!.schedules.map((s) => ({ value: s.id, label: s.name })));
const scheduleId = ref<number | null>(schedules.value[0]?.value ?? null);
const save = async () => {
  if (await act(() => call('PUT', `/servers/${props.serverId}/choice`, { databases: props.databases, mode: 'include', scheduleId: scheduleId.value, paused: false }), 'Auswahl gespeichert.')) props.close(true);
};
</script>

<template>
  <div class="stack">
    <p>{{ databases.join(', ') }}</p>
    <CoarFormField label="Zeitplan" hint="Geht vor allen Regeln."><CoarSelect v-model="scheduleId" :options="schedules" /></CoarFormField>
    <CoarDialogFooter>
      <CoarButton variant="secondary" @click="close()">Abbrechen</CoarButton>
      <CoarButton :disabled="!scheduleId" @click="save">Übernehmen</CoarButton>
    </CoarDialogFooter>
  </div>
</template>
