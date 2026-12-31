<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarNumberInput, CoarTextInput } from '@cocoar/vue-ui';
import { reactive, ref } from 'vue';
import { call, type Schedule, type Times, useAction } from '../api';
import TimesEditor from './TimesEditor.vue';

const props = defineProps<{ schedule?: Schedule; close: (saved?: boolean) => void }>();
const act = useAction();
const name = ref(props.schedule?.name ?? '');
const times = ref<Times>(props.schedule?.times ?? { kind: 'daily', everyHours: 6, at: ['03:30'], weekdays: [1], monthDays: [1], cron: null });
const retention = reactive({ ...(props.schedule?.retention ?? { last: 1, daily: 14, weekly: 8, monthly: 6 }) });
const valid = ref(false);
const busy = ref(false);
const kept = [['last', 'Neueste'], ['daily', 'Tage'], ['weekly', 'Wochen'], ['monthly', 'Monate']] as const;

async function save() {
  busy.value = true;
  const body = { name: name.value, times: times.value, retention, paused: props.schedule?.paused ?? false };
  if (await act(() => (props.schedule ? call('PUT', `/schedules/${props.schedule.id}`, body) : call('POST', '/schedules', body)), 'Zeitplan gespeichert.')) props.close(true);
  busy.value = false;
}
</script>

<template>
  <div class="stack">
    <CoarFormField label="Name"><CoarTextInput v-model="name" placeholder="Nächtlich" /></CoarFormField>
    <TimesEditor v-model="times" @valid="valid = $event" />
    <div class="tight">
      <h2>Aufbewahrung</h2>
      <p class="muted small">Behalten wird der jeweils letzte Stand jedes Tages, jeder Woche und jedes Monats. Backups von Hand und vor einem Restore bleiben, bis du sie löschst.</p>
    </div>
    <div class="keep">
      <CoarFormField v-for="[key, label] in kept" :key="key" :label="label"><CoarNumberInput :model-value="retention[key]" :min="0" :max="1000" @update:model-value="(n) => (retention[key] = n ?? 0)" /></CoarFormField>
    </div>
    <CoarDialogFooter>
      <CoarButton variant="secondary" @click="close()">Abbrechen</CoarButton>
      <CoarButton :disabled="!name.trim() || !valid" :loading="busy" @click="save">Speichern</CoarButton>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.keep { display: grid; grid-template-columns: repeat(auto-fit, minmax(90px, 1fr)); gap: 12px; }
</style>
