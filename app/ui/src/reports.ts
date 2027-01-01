import { call, overview } from './api';

export type Kind = 'postgres' | 's3';
export type SourceState = 'current' | 'failed' | 'overdue' | 'waiting' | 'none' | 'excluded' | 'paused';
export type Source = {
  serverId: number; server: string; kind: Kind; database: string; state: SourceState; scheduleId: number | null; last: string | null; due: string | null; next: string | null; message: string | null; proven: boolean | null;
};
export type Batch = {
  server: string; kind: 'backup' | 'restore' | 'probe'; schedule: string | null; trigger: string; start: string; end: string | null; databases: string[]; failed: string[]; cancelled: number; bytes: number;
};
export type Day = { date: string; ok: number; failed: number; cancelled: number; seconds: number; bytes: number; storage: Partial<Record<Kind, number>> | null };
export type Summary = {
  now: string; sources: Source[]; timeline: Batch[]; protection: { serverId: number; scheduleId: number; days: Day[] }[]; nextProbe: string | null; storage: Day['storage']; perWeek: number | null;
};
export type StoredSource = { server: string; database: string; kind: Kind; count: number; bytes: number };
export type Report = {
  from: string; to: string; today: string; first: string; since: string | null; months: string[]; days: Day[]; sources: StoredSource[];
  problems: { server: string; database: string; count: number; last: string; message: string | null; open: boolean }[];
  probes: { ok: number; failed: number }; restores: { ok: number; failed: number; last: { database: string; at: string } | null }; perWeek: number | null;
};

export const kinds: { key: Kind; name: string; color: string }[] = [
  { key: 'postgres', name: 'PostgreSQL', color: 'var(--series-1)' },
  { key: 's3', name: 'S3', color: 'var(--series-2)' },
];

export const loadSummary = () => call<Summary>('GET', '/summary');
export const loadReport = (query: string) => call<Report>('GET', `/reports?${query}`);
export const csvOf = (query: string) => `/api/reports/runs.csv?${query}`;

/** Days come as 2026-12-31, in the time zone of the app. */
export function day(date: string, options: Intl.DateTimeFormatOptions): string {
  return new Date(`${date}T00:00:00Z`).toLocaleDateString('de', { timeZone: 'UTC', ...options });
}
export const shortDay = (date: string) => day(date, { day: 'numeric', month: 'numeric' });
export const fullDay = (date: string) => day(date, { weekday: 'short', day: '2-digit', month: '2-digit', year: '2-digit' });
export const monthName = (month: string) => day(`${month}-01`, { month: 'long', year: 'numeric' });
/** Monday is 0. */
export const weekday = (date: string) => (new Date(`${date}T00:00:00Z`).getUTCDay() + 6) % 7;
/** For what gets printed: "today" is wrong on paper the day after. */
export const exact = (at: string) => new Date(at).toLocaleString('de', { timeZone: overview.value?.settings.timeZone, dateStyle: 'short', timeStyle: 'short' });
export const clock = (at: string | number) => new Date(at).toLocaleTimeString('de', { timeZone: overview.value?.settings.timeZone, timeStyle: 'short' });

export const total = <T>(items: T[], value: (item: T) => number) => items.reduce((sum, item) => sum + value(item), 0);
export const stored = (d: Day) => (d.storage ? total(Object.values(d.storage), (n) => n) : null);
export const percent = (part: number, whole: number) => `${(Math.floor((part / whole) * 1000) / 10).toLocaleString('de')} %`;
export const failures = (n: number) => `${n} Fehler`;

/** The groups that a chart shows as one bar each: days, or for longer ranges weeks and months. */
export function periods(days: Day[]): { label: string; title: string; days: Day[] }[] {
  const by = days.length <= 31 ? 'day' : days.length <= 100 ? 'week' : 'month';
  const monday = (d: Day) => new Date(Date.parse(`${d.date}T00:00:00Z`) - weekday(d.date) * 86_400_000).toISOString().slice(0, 10);
  return [...Map.groupBy(days, (d) => (by === 'day' ? d.date : by === 'week' ? monday(d) : d.date.slice(0, 7)))].map(([key, inside]) => ({
    label: by === 'month' ? day(`${key}-01`, { month: 'short' }) : shortDay(key),
    title: by === 'day' ? fullDay(key) : by === 'week' ? `${shortDay(inside[0]!.date)} bis ${shortDay(inside.at(-1)!.date)}` : monthName(key),
    days: inside,
  }));
}

/** How the backups grow, and how long the free space lasts at that pace. */
export function growth(perWeek: number | null, size: (bytes: number) => string): string {
  if (!perWeek) return '';
  if (perWeek < 0) return `Wird um etwa ${size(-perWeek)} pro Woche kleiner.`;
  const free = overview.value!.store.free;
  const weeks = (free ?? 0) / perWeek;
  const lasts = weeks < 9 ? `${Math.floor(weeks)} Wochen` : weeks < 104 ? `${Math.floor(weeks / 4.35)} Monate` : weeks < 520 ? `${Math.floor(weeks / 52)} Jahre` : 'mehr als 10 Jahre';
  return `Wächst um etwa ${size(perWeek)} pro Woche.${free === null ? '' : ` Der Platz reicht so noch rund ${lasts}.`}`;
}
