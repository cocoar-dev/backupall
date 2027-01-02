import type { Times } from './api';

export type ChannelKind = 'homeassistant' | 'mail' | 'webhook';
export type ChannelSettings = { url: string | null; service: string | null; host: string | null; port: number; tls: 'starttls' | 'tls' | 'none'; user: string | null; from: string | null; to: string | null };
export type NotifyEvent = 'failed' | 'overdue' | 'recovered' | 'restored';
export type Channel = {
  id: number; kind: ChannelKind; name: string; settings: ChannelSettings; hasSecret: boolean; events: NotifyEvent[]; summary: Times | null; paused: boolean;
  lastOkAt: string | null; lastError: string | null; lastErrorAt: string | null; waiting: number;
};
export type SentMessage = { id: number; channel: string; kind: 'problem' | 'recovered' | 'restored' | 'summary'; title: string; text: string; at: string; state: 'pending' | 'sent' | 'failed'; error: string | null };
export type Notifications = { channels: Channel[]; recent: SentMessage[] };

export const kinds: Record<ChannelKind, { label: string; icon: string }> = {
  homeassistant: { label: 'Home Assistant', icon: 'house' }, mail: { label: 'E-Mail', icon: 'mail' }, webhook: { label: 'Webhook', icon: 'webhook' },
};
export const events: { value: NotifyEvent; label: string; hint: string }[] = [
  { value: 'failed', label: 'Lauf gescheitert', hint: 'Backup, Restore oder Probe-Restore. Was zusammen scheitert, kommt als eine Meldung.' },
  { value: 'overdue', label: 'Backup überfällig', hint: '3 Stunden nach der geplanten Zeit noch kein neues Backup, oder der Backup-Ordner fehlt.' },
  { value: 'recovered', label: 'Läuft wieder', hint: 'Erster Erfolg nach einem gemeldeten Problem.' },
  { value: 'restored', label: 'Restore fertig', hint: 'Eine Datenbank oder Dateien eines Buckets sind wiederhergestellt.' },
];
/** What the server takes. Without a secret it keeps the one it has. */
export const inputOf = (c: Channel) => ({ kind: c.kind, name: c.name, settings: c.settings, secret: null as string | null, events: c.events, summary: c.summary, paused: c.paused });
