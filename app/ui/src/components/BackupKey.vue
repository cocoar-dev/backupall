<script setup lang="ts">
import { CoarButton } from '@cocoar/vue-ui';
import { ref } from 'vue';

const props = defineProps<{ value: string }>();
const text = ref<HTMLElement>();
const label = ref('Kopieren');

async function copy() {
  // Without HTTPS the browser offers no clipboard. The text is selected then.
  try { await navigator.clipboard.writeText(props.value); label.value = 'Kopiert'; } catch { getSelection()?.selectAllChildren(text.value!); label.value = 'Markiert, bitte kopieren'; }
}
</script>

<template>
  <div class="stack">
    <code ref="text" class="mono" data-testid="key">{{ value }}</code>
    <div><CoarButton variant="secondary" size="s" @click="copy">{{ label }}</CoarButton></div>
  </div>
</template>
