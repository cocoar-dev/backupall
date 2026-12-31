import type { Retention, Times } from './api';
import { overview } from './api';

const zone = () => overview.value?.settings.timeZone;

export function size(bytes: number): string {
  if (bytes < 1000) return `${bytes} B`;
  const units = ['kB', 'MB', 'GB', 'TB'];
  let value = bytes;
  let unit = -1;
  while (value >= 1000 && unit < units.length - 1) { value /= 1000; unit++; }
  return `${value.toLocaleString('de', { maximumFractionDigits: value < 10 ? 1 : 0 })} ${units[unit]}`;
}

export const number = (n: number) => n.toLocaleString('de');
export const count = (n: number, one: string, many: string) => `${number(n)} ${n === 1 ? one : many}`;

export function when(iso: string): string {
  const date = new Date(iso);
  const day = (d: Date) => d.toLocaleDateString('de', { timeZone: zone(), dateStyle: 'short' });
  const time = date.toLocaleTimeString('de', { timeZone: zone(), timeStyle: 'short' });
  const days: [number, string][] = [[0, 'heute'], [-1, 'gestern'], [1, 'morgen']];
  const near = days.find(([offset]) => day(new Date(Date.now() + offset * 86_400_000)) === day(date));
  return `${near ? near[1] : date.toLocaleDateString('de', { timeZone: zone(), weekday: 'short', day: '2-digit', month: '2-digit', year: '2-digit' })}, ${time}`;
}

export function duration(seconds: number): string {
  if (seconds < 60) return `${Math.max(1, Math.round(seconds))} s`;
  const minutes = Math.round(seconds / 60);
  return minutes < 60 ? `${minutes} min` : `${Math.floor(minutes / 60)} h ${minutes % 60} min`;
}

/** Monday first, with the numbers of cron. */
export const weekdays: [number, string][] = [[1, 'Mo'], [2, 'Di'], [3, 'Mi'], [4, 'Do'], [5, 'Fr'], [6, 'Sa'], [0, 'So']];

export function describeTimes(times: Times): string {
  const at = (times.at ?? []).join(', ');
  switch (times.kind) {
    case 'hourly': return `${times.everyHours === 1 ? 'jede Stunde' : `alle ${times.everyHours} Stunden`}, Minute ${Number(times.at?.[0]?.slice(3) ?? 0)}`;
    case 'daily': return `täglich um ${at}`;
    case 'weekly': return `${weekdays.filter(([n]) => times.weekdays?.includes(n)).map(([, name]) => name).join(', ')} um ${at}`;
    case 'monthly': return `am ${[...(times.monthDays ?? [])].sort((a, b) => a - b).map((d) => (d === 32 ? 'letzten Tag' : `${d}.`)).join(', ')} im Monat um ${at}`;
    case 'cron': return `Cron: ${times.cron}`;
  }
}

export function describeRetention(r: Retention): string {
  const parts = [[r.last, 'neueste'], [r.daily, 'tägliche'], [r.weekly, 'wöchentliche'], [r.monthly, 'monatliche']] as const;
  return parts.filter(([n]) => n > 0).map(([n, name]) => `${n} ${name}`).join(', ');
}

/** The same as on the server: * stands for any text, ? for one character. */
export function matches(pattern: string, name: string): boolean {
  return new RegExp(`^${pattern.replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '.*').replace(/\?/g, '.')}$`, 's').test(name);
}

export const triggers: Record<string, string> = { schedule: 'Zeitplan', manual: 'von Hand', 'before-restore': 'vor Restore' };
