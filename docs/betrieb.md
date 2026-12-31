# Betrieb

Die App ist ein Container auf dem NAS. Sie holt die Backups über das VPN ab, der Rootserver hat keinen Zugang zu ihnen.

## Installieren

1. Auf dem NAS zwei Ordner anlegen, einen für die Daten der App und einen für die Backups.
2. Mit `id <benutzer>` die Nummern des Benutzers nachsehen, dem die Ordner gehören. `root` geht nicht.
3. Neben `compose.yaml` eine Datei `.env` anlegen:

   ```bash
   PUID=1026
   PGID=100
   DATA_FOLDER=/volume1/docker/backupall
   BACKUP_FOLDER=/volume1/backups/postgres
   ```

4. `docker compose up -d --build` ausführen und `http://<nas>:8080` öffnen.
5. Ein Passwort wählen. **Den Schlüssel der Backups außerhalb des NAS aufheben.** Ohne ihn sind sie nicht lesbar.

Bis ein Passwort gewählt ist, kann das jeder im Netz tun. Die App deshalb gleich nach dem Start einrichten und nie ins Internet stellen. Sie spricht nur HTTP.

## Zugang zu PostgreSQL

Am besten mit einem Superuser. Ein Benutzer, der nur `pg_read_all_data` hat, reicht zum Sichern der meisten Datenbanken. Dann fehlen im Backup aber die Passwörter der Rollen, und wiederherstellen kann er nicht.

## Was wo liegt

| Ordner | Inhalt |
| --- | --- |
| `/data` | Server, Regeln, Zeitpläne, Verlauf, dazu `secret.key` (für die Passwörter der Server) und `backup.key` (für die Backups) |
| `/backups` | Je Backup ein Ordner `<server>/<datenbank>/<zeit>` mit Dump, Rollen und Beschreibung |
| `/work` | Platz für Probe-Restores, das Eineinhalbfache der größten Datenbank |

Geht `/data` verloren, findet eine neue Installation alle Backups wieder. Lesen kann sie diese nur mit dem alten Schlüssel: Vor dem ersten Start `backup.key` mit dem aufgehobenen Schlüssel in `/data` anlegen. Heißt der Server wieder gleich, gehören die alten Backups wieder zu ihm.

## Gut zu wissen

- Die Aufbewahrung räumt nur Backups auf, die der Zeitplan selbst gemacht hat. Backups von Hand und vor einem Restore bleiben, bis sie jemand löscht.
- Beim Überschreiben einer Datenbank geht verloren, was zwischen ihrer Sicherung und dem Umschalten geschrieben wurde. Die Anwendung am besten vorher anhalten. Auf dem Server braucht es kurz Platz für beide Stände.
- Während eines Backups warten Änderungen am Schema der Datenbank, normales Lesen und Schreiben nicht.
- **Passwort vergessen:** im Ordner `/data` eine leere Datei `reset-password` anlegen und den Container neu starten.
