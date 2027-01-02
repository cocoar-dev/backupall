<script setup lang="ts">
import { CoarButton, CoarDialogFooter, CoarFormField, CoarNotice, CoarTextInput } from '@cocoar/vue-ui';
import { computed, reactive } from 'vue';
import type { Backup } from '../api';
import { count, when } from '../format';
import { total } from '../reports';

/** Nothing is replaced before its name was typed. */
const props = defineProps<{ targets: { name: string; backup: Backup; connections: number }[]; close: (sure?: boolean) => void }>();
const typed = reactive(props.targets.map(() => ''));
const connections = computed(() => total(props.targets, (t) => t.connections));
const one = props.targets.length === 1;
</script>

<template>
  <div class="stack">
    <p v-if="one">Was seit dem Stand <strong>{{ when(targets[0]!.backup.createdAt) }}</strong> geschrieben wurde, ist danach nicht mehr in der Datenbank. Der jetzige Stand wird vorher als eigenes Backup gesichert.</p>
    <p v-else>Was seit dem jeweiligen Stand geschrieben wurde, ist danach nicht mehr in den Datenbanken. Die jetzigen Stände werden vorher gesichert.</p>
    <CoarNotice v-if="connections" variant="warning">{{ connections === 1 ? 'Gerade ist eine Verbindung offen.' : `Gerade sind ${connections} Verbindungen offen.` }} Beim Umschalten werden sie getrennt. Halte die Anwendung am besten vorher an.</CoarNotice>
    <CoarFormField v-for="(target, i) in targets" :key="target.name" :label="`Zum Bestätigen „${target.name}“ eintippen`"><CoarTextInput v-model="typed[i]" autocomplete="off" /></CoarFormField>
    <CoarDialogFooter>
      <CoarButton variant="secondary" @click="close()">Abbrechen</CoarButton>
      <CoarButton variant="danger" :disabled="targets.some((t, i) => typed[i] !== t.name)" @click="close(true)">{{ one ? 'Ersetzen' : `${count(targets.length, 'Datenbank', 'Datenbanken')} ersetzen` }}</CoarButton>
    </CoarDialogFooter>
  </div>
</template>
