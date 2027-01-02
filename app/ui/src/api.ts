import { useToast } from '@cocoar/vue-ui';
import { reactive, ref } from 'vue';

export type Times = { kind: 'hourly' | 'daily' | 'weekly' | 'monthly' | 'cron'; everyHours: number; at: string[] | null; weekdays: number[] | null; monthDays: number[] | null; cron: string | null };
export type Retention = { last: number; daily: number; weekly: number; monthly: number };
export type Schedule = { id: number; name: string; times: Times; retention: Retention; paused: boolean; nextRun: string | null };
export type Rule = { id: number; pattern: string; scheduleId: number; paused: boolean };
export type Probe = { at: string; ok: boolean; message: string; seconds: number };
export type BucketFacts = { objects: number; size: number; added: number; changed: number; removed: number; storedBytes: number; missing: string[] };
export type BucketFolder = { key: string; objects: number; size: number; lastModified: string };
export type BucketFile = { key: string; size: number; lastModified: string; contentType: string | null };
export type Backup = {
  id: string; serverKey: string; serverName: string; database: string; createdAt: string; trigger: string; seconds: number; size: number; databaseSize: number;
  version: string | null; tables: number | null; extensions: string[] | null; rolePasswords: boolean; probe: Probe | null; bucket: BucketFacts | null;
};
export type DatabaseState = 'rule' | 'manual' | 'excluded' | 'paused' | 'none';
export type DatabaseRow = {
  name: string; size: number | null; goneAt: string | null; state: DatabaseState; scheduleId: number | null; ruleId: number | null; mode: 'auto' | 'include' | 'exclude'; paused: boolean;
  nextRun: string | null; last: Backup | null; backups: number; backupSize: number; error: string | null;
};
export type Server = {
  id: number; kind: 'postgres' | 's3'; region: string | null; key: string; name: string; host: string; port: number; username: string; parallel: number; error: string | null; checkedAt: string | null; rules: Rule[]; databases: DatabaseRow[];
};
export type Orphan = { serverKey: string; serverName: string; database: string; last: Backup; backups: number; backupSize: number };
export type Run = {
  id: number; kind: 'backup' | 'restore' | 'probe'; serverId: number | null; serverName: string; database: string; status: 'queued' | 'running' | 'ok' | 'failed' | 'cancelled'; trigger: string;
  createdAt: string; startedAt: string | null; finishedAt: string | null; bytes: number; step: string | null; done: number | null; total: number | null; message: string | null; backupId: string | null; overwrites: boolean;
};
export type Overview = {
  servers: Server[]; orphans: Orphan[]; schedules: Schedule[]; running: Run[]; settings: { timeZone: string; probes: Times | null }; store: { error: string | null; free: number | null; total: number | null };
};
export type RestoreCheck = { targetExists: boolean; fits: string[]; problems: string[]; missingRoles: string[]; notes: string[]; connections: number };

export const session = reactive({ state: 'loading' as 'loading' | 'setup' | 'signedOut' | 'ready' | 'unreachable' });
export const overview = ref<Overview | null>(null);

export async function call<T = void>(method: string, path: string, body?: unknown): Promise<T> {
  let response: Response;
  try {
    response = await fetch(`/api${path}`, { method, headers: body === undefined ? {} : { 'Content-Type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
  } catch {
    throw new Error('Die App ist nicht erreichbar.');
  }
  if (response.status === 401) {
    session.state = 'signedOut';
    throw new Error('Bitte wieder anmelden.');
  }
  const text = await response.text();
  if (response.ok) return (text ? JSON.parse(text) : undefined) as T;
  if (response.status === 429) throw new Error('Zu viele Versuche. Bitte eine Minute warten.');
  let message = '';
  try { message = (JSON.parse(text) as { error?: string }).error ?? ''; } catch { /* Not an answer of the app. */ }
  throw new Error(message || `Unerwarteter Fehler (${response.status}).`);
}

export async function loadSession() {
  try {
    const state = await call<{ setup: boolean; signedIn: boolean }>('GET', '/state');
    session.state = state.setup ? 'setup' : state.signedIn ? 'ready' : 'signedOut';
    if (session.state === 'ready') await refresh();
  } catch {
    session.state = 'unreachable';
  }
}

export async function refresh() {
  overview.value = await call<Overview>('GET', '/overview');
}

export function download(url: string) {
  const link = document.createElement('a');
  link.href = url;
  link.download = '';
  link.click();
}

/** Runs an action, says what came of it, and brings the overview up to date. */
export function useAction() {
  const toast = useToast();
  return async (work: () => Promise<unknown>, done?: string): Promise<boolean> => {
    try {
      await work();
      if (done) toast.success(done, { position: 'bottom-right' });
      await refresh();
      return true;
    } catch (error) {
      toast.error((error as Error).message, { position: 'bottom-right' });
      return false;
    }
  };
}
