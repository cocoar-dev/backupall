<script setup lang="ts">
import { CoarButton, CoarFormField, CoarNumberInput, CoarSegmentedControl, CoarTextInput } from '@cocoar/vue-ui';
import { computed, ref, watch } from 'vue';
import { call, type Times } from '../api';
import { weekdays, when } from '../format';

const times = defineModel<Times>({ required: true });
const emit = defineEmits<{ valid: [boolean] }>();

const kinds = [
  { value: 'hourly', label: 'Stündlich' }, { value: 'daily', label: 'Täglich' }, { value: 'weekly', label: 'Wöchentlich' }, { value: 'monthly', label: 'Monatlich' }, { value: 'cron', label: 'Cron' },
] as const;
const change = (part: Partial<Times>) => (times.value = { ...times.value, ...part });
/** What the other kinds need gets a start, so that switching never shows an empty choice. */
const choose = (kind: Times['kind']) => change({ kind, at: times.value.at?.length ? times.value.at : ['03:30'], weekdays: times.value.weekdays ?? [1], monthDays: times.value.monthDays ?? [1], cron: times.value.cron ?? '30 3 * * *' });
const at = computed(() => times.value.at ?? []);
const setAt = (index: number, value: string) => change({ at: at.value.map((t, i) => (i === index ? value : t)) });
const toggle = (list: number[] | null, n: number) => (list?.includes(n) ? list.filter((x) => x !== n) : [...(list ?? []), n]);
const monthDays = [...Array.from({ length: 31 }, (_, i) => [i + 1, String(i + 1)] as const), [32, 'Letzter'] as const];

const next = ref<string[]>([]);
const error = ref('');
let asked = 0;
watch(times, async (value) => {
  const mine = ++asked;
  try {
    const runs = await call<string[]>('POST', '/schedules/preview', value);
    if (mine === asked) [next.value, error.value] = [runs, ''];
  } catch (e) { if (mine === asked) [next.value, error.value] = [[], (e as Error).message]; }
  if (mine === asked) emit('valid', !error.value);
}, { immediate: true, deep: true });
</script>

<template>
  <div class="stack">
    <CoarSegmentedControl :model-value="times.kind" :options="[...kinds]" aria-label="Art" @update:model-value="choose" />
    <div v-if="times.kind === 'hourly'" class="two">
      <CoarFormField label="Abstand in Stunden"><CoarNumberInput :model-value="times.everyHours" :min="1" :max="23" stepper-buttons="both" @update:model-value="(n) => change({ everyHours: n ?? 1 })" /></CoarFormField>
      <CoarFormField label="Minute"><CoarNumberInput :model-value="Number(at[0]?.slice(3) ?? 0)" :min="0" :max="59" @update:model-value="(n) => change({ at: [`00:${String(n ?? 0).padStart(2, '0')}`] })" /></CoarFormField>
    </div>
    <CoarFormField v-else-if="times.kind === 'cron'" label="Cron-Ausdruck" hint="Minute, Stunde, Tag, Monat, Wochentag. Zum Beispiel 0 3 * * 1-5"><CoarTextInput :model-value="times.cron ?? ''" placeholder="0 3 * * *" @update:model-value="(cron) => change({ cron })" /></CoarFormField>
    <template v-else>
      <fieldset v-if="times.kind === 'weekly'"><legend>Wochentage</legend>
        <div class="chips"><button v-for="[n, name] in weekdays" :key="n" type="button" :aria-pressed="times.weekdays?.includes(n) ?? false" @click="change({ weekdays: toggle(times.weekdays, n) })">{{ name }}</button></div>
      </fieldset>
      <fieldset v-if="times.kind === 'monthly'"><legend>Tage im Monat</legend>
        <div class="chips"><button v-for="[n, name] in monthDays" :key="n" type="button" :aria-pressed="times.monthDays?.includes(n) ?? false" @click="change({ monthDays: toggle(times.monthDays, n) })">{{ name }}</button></div>
      </fieldset>
      <fieldset><legend>Uhrzeiten</legend>
        <div class="row">
          <span v-for="(time, i) in at" :key="i" class="time">
            <input type="time" :value="time" :aria-label="`Uhrzeit ${i + 1}`" @input="setAt(i, ($event.target as HTMLInputElement).value)" />
            <CoarButton v-if="at.length > 1" variant="ghost" size="xs" icon-start="x" :aria-label="`${time} entfernen`" @click="change({ at: at.filter((_, j) => j !== i) })" />
          </span>
          <CoarButton variant="tertiary" size="s" icon-start="plus" @click="change({ at: [...at, '12:00'] })">Uhrzeit</CoarButton>
        </div>
      </fieldset>
    </template>
    <p v-if="error" class="bad small" role="alert">{{ error }}</p>
    <p v-else class="muted small" data-testid="next-runs">Nächste Läufe: {{ next.map(when).join(' · ') }}</p>
  </div>
</template>

<style scoped>
fieldset { margin: 0; padding: 0; border: 0; min-width: 0; }
legend { padding: 0 0 6px; font-weight: 500; }
.chips { display: flex; flex-wrap: wrap; gap: 6px; }
.chips button { min-width: 38px; height: 34px; padding: 0 9px; border: 1px solid var(--coar-border-input); border-radius: 6px; background: var(--coar-background-neutral-primary); color: inherit; font: inherit; cursor: pointer; }
.chips button[aria-pressed='true'] { border-color: var(--coar-background-accent-primary); background: var(--coar-background-accent-primary); color: var(--coar-text-on-accent); }
.chips button:focus-visible, input:focus-visible { outline: 2px solid var(--coar-border-accent-primary); outline-offset: 2px; }
.time { display: inline-flex; align-items: center; }
input { height: 34px; padding: 0 8px; border: 1px solid var(--coar-border-input); border-radius: 6px; background: var(--coar-background-neutral-primary); color: inherit; font: inherit; }
</style>
