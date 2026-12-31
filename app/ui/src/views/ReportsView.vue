<script setup lang="ts">
import { useRoute } from 'vue-router';
import MonthReport from '../components/MonthReport.vue';
import RangeReport from '../components/RangeReport.vue';

const route = useRoute();
</script>

<template>
  <MonthReport v-if="route.params.month" :key="String(route.params.month)" :month="String(route.params.month)" />
  <RangeReport v-else />
</template>
