<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarSelect, CoarSwitch, CoarTextInput } from '@cocoar/vue-ui';
import { computed, ref } from 'vue';
import { call, overview, type Server, useAction } from '../api';
import { matches } from '../format';

const props = defineProps<{ server: Server; close: (saved?: boolean) => void }>();
const act = useAction();
const schedules = computed(() => overview.value!.schedules.map((s) => ({ value: s.id, label: s.name })));
const rules = ref(props.server.rules.map((r) => ({ key: r.id, pattern: r.pattern, scheduleId: r.scheduleId, paused: r.paused })));
let key = -1;
const add = () => rules.value.push({ key: key--, pattern: '', scheduleId: schedules.value[0]?.value ?? 0, paused: false });
if (rules.value.length === 0) add();

const names = props.server.databases.filter((d) => !d.goneAt);
/** Each database belongs to the first rule that matches, unless it was chosen by hand. */
const hits = computed(() => rules.value.map((rule, i) => names.filter((d) => rule.pattern.trim() && matches(rule.pattern.trim(), d.name)).map((d) => ({
  name: d.name,
  why: d.mode === 'exclude' ? 'ausgenommen' : d.mode === 'include' ? 'von Hand' : rules.value.slice(0, i).some((r) => matches(r.pattern.trim(), d.name)) ? 'frühere Regel' : '',
}))));
function move(i: number, by: number) {
  const [rule] = rules.value.splice(i, 1);
  rules.value.splice(i + by, 0, rule!);
}
const busy = ref(false);
async function save() {
  busy.value = true;
  if (await act(() => call('PUT', `/servers/${props.server.id}/rules`, rules.value), 'Regeln gespeichert.')) props.close(true);
  busy.value = false;
}
</script>

<template>
  <div class="stack">
    <p class="muted"><code>*</code> steht für beliebigen Text, <code>modgud_*</code> also für alles, was so beginnt. Was neu dazukommt und passt, ist beim nächsten Lauf automatisch dabei. Treffen mehrere Regeln, gilt die oberste.</p>
    <div v-for="(rule, i) in rules" :key="rule.key" class="panel rule stack" data-testid="rule">
      <div class="fields">
        <CoarFormField label="Muster"><CoarTextInput v-model="rule.pattern" :placeholder="server.kind === 's3' ? '*' : 'modgud_*'" /></CoarFormField>
        <CoarFormField label="Zeitplan"><CoarSelect v-model="rule.scheduleId" :options="schedules" /></CoarFormField>
      </div>
      <p class="small" data-testid="hits">
        <template v-if="hits[i]!.length"><strong>{{ hits[i]!.filter((h) => !h.why).length }} Treffer:</strong> <span v-for="(hit, j) in hits[i]" :key="hit.name" :class="{ muted: hit.why }">{{ j ? ', ' : ' ' }}<s v-if="hit.why">{{ hit.name }}</s><template v-else>{{ hit.name }}</template>{{ hit.why ? ` (${hit.why})` : '' }}</span></template>
        <span v-else class="muted">{{ rule.pattern.trim() ? 'Trifft derzeit nichts.' : 'Tippe ein Muster, dann siehst du hier die Treffer.' }}</span>
      </p>
      <div class="row">
        <CoarSwitch :model-value="!rule.paused" label="Aktiv" size="s" @update:model-value="(on: boolean) => (rule.paused = !on)" />
        <span class="grow" />
        <CoarButton variant="ghost" size="s" icon-start="arrow-up" aria-label="Nach oben" :disabled="i === 0" @click="move(i, -1)" />
        <CoarButton variant="ghost" size="s" icon-start="arrow-down" aria-label="Nach unten" :disabled="i === rules.length - 1" @click="move(i, 1)" />
        <CoarButton variant="ghost" size="s" icon-start="trash-2" aria-label="Regel entfernen" @click="rules.splice(i, 1)" />
      </div>
    </div>
    <div><CoarButton variant="tertiary" size="s" icon-start="plus" @click="add">Regel</CoarButton></div>
    <CoarDialogFooter>
      <CoarButton variant="secondary" @click="close()">Abbrechen</CoarButton>
      <CoarButton :disabled="rules.some((r) => !r.pattern.trim() || !r.scheduleId)" :loading="busy" @click="save">Speichern</CoarButton>
    </CoarDialogFooter>
  </div>
</template>

<style scoped>
.rule { gap: 10px; padding: 12px; }
.fields { display: grid; grid-template-columns: repeat(auto-fit, minmax(200px, 1fr)); gap: 12px; }
</style>
