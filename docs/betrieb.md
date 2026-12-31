# Betrieb

Die App ist ein Container auf dem NAS. Sie holt die Backups über das VPN ab, der Rootserver hat keinen Zugang zu ihnen.

## Installieren

Das Image entsteht auf dem eigenen Rechner. Auf dem NAS wird nichts gebaut.

1. Auf dem NAS drei Ordner anlegen: für die Installation, für die Daten der App und für die Backups. Die letzten beiden darf nur ihr Besitzer lesen (`chmod 700`).
2. Mit `id <benutzer>` die Nummern des Benutzers nachsehen, dem die Ordner gehören. `root` geht nicht.
3. `compose.yaml` in den Ordner der Installation legen, daneben eine Datei `.env`:

   ```bash
   PUID=1026
   PGID=100
   PORT=8095
   DATA_FOLDER=/volume1/docker/backupall/data
   BACKUP_FOLDER=/volume1/backup/postgres
   ```

4. Auf dem eigenen Rechner das Image bauen und in denselben Ordner legen:

   ```bash
   docker build --platform linux/amd64 --provenance=false -f app/docker/Dockerfile -t backupall:nas .
   docker save backupall:nas | gzip -1 | ssh <nas> 'cat > /volume1/docker/backupall/backupall.tar.gz'
   ```

5. Auf dem NAS starten. Docker verlangt dort `sudo`:

   ```bash
   cd /volume1/docker/backupall
   sudo sh -c '/usr/local/bin/docker load -i backupall.tar.gz && /usr/local/bin/docker compose up -d'
   ```

6. `http://<nas>:8095` öffnen und ein Passwort wählen. **Den Schlüssel der Backups außerhalb des NAS aufheben.** Ohne ihn sind sie nicht lesbar.

Zum Aktualisieren die Schritte 4 und 5 wiederholen. Daten und Backups bleiben.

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
