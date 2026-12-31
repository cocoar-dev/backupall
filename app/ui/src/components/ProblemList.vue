<script setup lang="ts">
import { CoarTag } from '@cocoar/vue-ui';
import { exact, type Report } from '../reports';

defineProps<{ problems: Report['problems'] }>();
</script>

<template>
  <ul class="problems">
    <li v-for="p in problems" :key="`${p.server}/${p.database}`">
      <div class="problem">
        <div><strong>{{ p.database }}</strong><div class="muted small">{{ p.server }}</div></div>
        <div class="what">{{ p.count > 1 ? `${p.count} Fehler, zuletzt ` : '' }}{{ exact(p.last) }}<div v-if="p.message" class="muted small">{{ p.message }}</div></div>
        <CoarTag size="s" :variant="p.open ? 'error' : 'success'">{{ p.open ? 'kein gutes Backup' : 'wieder gesichert' }}</CoarTag>
      </div>
    </li>
  </ul>
</template>

<style scoped>
.problems { margin: 0; padding: 0; list-style: none; }
/* Each row is the container, not the list: a container does not break across printed pages. */
li { container-type: inline-size; padding: 10px 0; border-top: 1px solid var(--coar-border-neutral-tertiary); break-inside: avoid; }
.panel > .problems li { padding-inline: 16px; }
.problem { display: grid; grid-template-columns: minmax(0, 1fr) minmax(0, 2fr) 130px; gap: 6px 16px; align-items: start; justify-items: start; overflow-wrap: anywhere; }
strong { font-weight: 600; }
@container (max-width: 590px) {
  .problem { grid-template-columns: minmax(0, 1fr) auto; }
  .what { grid-area: 2 / 1 / auto / span 2; }
}
</style>
