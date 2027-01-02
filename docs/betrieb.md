# Betrieb

Die App ist ein Container auf dem NAS. Sie holt die Backups von den PostgreSQL-Servern und S3-Speichern ab. Die Server selbst haben keinen Zugang zu ihnen.

## Installieren

Auf dem NAS wird nichts gebaut. Das Image kommt fertig von `ghcr.io/cocoar-dev/backupall` oder [vom eigenen Rechner](#image-selbst-bauen).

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

4. Auf dem NAS starten. Docker verlangt dort `sudo`:

   ```bash
   cd /volume1/docker/backupall
   sudo sh -c '/usr/local/bin/docker compose pull && /usr/local/bin/docker compose up -d'
   ```

5. `http://<nas>:8095` öffnen und ein Passwort wählen. **Den Schlüssel der Backups außerhalb des NAS aufheben.** Ohne ihn sind sie nicht lesbar.

Zum Aktualisieren Schritt 4 wiederholen. Daten und Backups bleiben.

Bis ein Passwort gewählt ist, kann das jeder im Netz tun. Die App deshalb gleich nach dem Start einrichten und nie ins Internet stellen. Sie spricht nur HTTP.

## Image selbst bauen

Statt Schritt 4, auch beim Aktualisieren:

1. In der `.env` auf dem NAS `IMAGE=backupall:nas` ergänzen. Ohne diese Zeile nimmt `compose.yaml` das veröffentlichte Image, `latest`. Mit `IMAGE=ghcr.io/cocoar-dev/backupall:<version>` bleibt es bei einer bestimmten Version.
2. Auf dem eigenen Rechner das Image bauen und in den Ordner der Installation legen:

   ```bash
   docker build --platform linux/amd64 --provenance=false -f app/docker/Dockerfile -t backupall:nas .
   docker save backupall:nas | gzip -1 | ssh <nas> 'cat > /volume1/docker/backupall/backupall.tar.gz'
   ```

3. Auf dem NAS laden und starten:

   ```bash
   cd /volume1/docker/backupall
   sudo sh -c '/usr/local/bin/docker load -i backupall.tar.gz && /usr/local/bin/docker compose up -d'
   ```

## Zugang zu PostgreSQL

Am besten mit einem Superuser. Ein Benutzer, der nur `pg_read_all_data` hat, reicht zum Sichern der meisten Datenbanken. Dann fehlen im Backup aber die Passwörter der Rollen, und wiederherstellen kann er nicht.

## Zugang zu einem S3-Speicher

Die App spricht mit jedem Server, der S3 kann, etwa SeaweedFS, Garage oder Hetzner Object Storage. Zum Sichern genügt ein Schlüssel, der Buckets auflisten und lesen darf. Zum Zurücklegen von Dateien muss er auch schreiben dürfen. Bei SeaweedFS legst du dafür in der Admin-Oberfläche (Port 23646) einen Benutzer mit `List` und `Read` an. Nur wenn SeaweedFS mit `-s3.config` startet, steht er stattdessen in dieser Datei:

```json
{ "name": "backupall", "credentials": [{ "accessKey": "<schlüssel>", "secretKey": "<geheim>" }], "actions": ["List", "Read"] }
```

„Verbindung testen“ sieht in jeden Bucket hinein und nennt die, bei denen Rechte fehlen. S3 kennt keine Größe eines Buckets: Vor dem ersten Backup zählt die App dafür alle Dateien. Dauert das länger als zehn Sekunden, steht dort bis zum ersten Backup ein Strich.

- Der erste Lauf kopiert alles, jeder weitere nur neue und geänderte Dateien. Trotzdem ist jeder Stand vollständig.
- Was im Bucket gelöscht wird, bleibt in den früheren Ständen, bis deren Aufbewahrung endet.
- Gesichert werden Inhalt, Dateityp und Metadaten, aber nicht Rechte, Tags, Einstellungen des Buckets und ältere Versionen einer Datei.
- Kann der Server einzelne Dateien nicht lesen, wird der Rest trotzdem gesichert. Der Lauf gilt als gescheitert und nennt die Dateien, und ältere Stände bleiben. Ebenso, wenn ein Bucket auf einmal leer ist.

## Was wo liegt

| Ordner | Inhalt |
| --- | --- |
| `/data` | Server, Regeln, Zeitpläne, Verlauf, Zahlen der Berichte, Kanäle für Meldungen, dazu `secret.key` (für die Passwörter und Schlüssel der Quellen und Kanäle) und `backup.key` (für die Backups) |
| `/backups` | Je Backup ein Ordner `<server>/<datenbank>/<zeit>` mit Dump, Rollen und Beschreibung. Bei einem Bucket hat jeder Stand die Liste seiner Dateien, sie selbst liegen in `<server>/<bucket>/objects` |
| `/work` | Platz für Probe-Restores, das Eineinhalbfache der größten Datenbank |

Geht `/data` verloren, findet eine neue Installation alle Backups wieder. Lesen kann sie diese nur mit dem alten Schlüssel: Vor dem ersten Start `backup.key` mit dem aufgehobenen Schlüssel in `/data` anlegen. Heißt der Server wieder gleich, gehören die alten Backups wieder zu ihm.

## Meldungen

Unter „Meldungen“ einen Kanal anlegen und testen. Token, Passwort und die Adresse eines Webhooks liegen verschlüsselt in `/data`, die App zeigt sie nicht mehr an.

**Home Assistant**

1. In Home Assistant auf das eigene Profil gehen, dann „Sicherheit“, „Langlebige Zugriffstoken“, „Token erstellen“. Der Token erscheint nur einmal. Er darf alles, was sein Benutzer darf, deshalb am besten einen eigenen Benutzer ohne Administratorrechte dafür anlegen.
2. In backupall die Adresse eintragen, zum Beispiel `http://192.0.2.20:8123`, dazu den Token, und „Dienste laden“.
3. Den Dienst wählen: `mobile_app_…` schickt aufs Handy mit der App von Home Assistant, `persistent_notification` zeigt die Meldung nur in Home Assistant.

**E-Mail**

Mailserver, Port und Verschlüsselung stehen beim Mailanbieter: meist STARTTLS mit Port 587 oder TLS mit Port 465. Verlangt das Konto eine Anmeldung in zwei Schritten, braucht es statt des Passworts oft ein App-Passwort. Der Absender muss meist zum Konto gehören.

**Webhook**

Die Adresse bekommt ein `POST` mit JSON: `app`, `kind` (`problem`, `recovered`, `restored`, `summary` oder `test`), `title`, `text` und `at`.

**Wann etwas kommt**

- Was zusammen scheitert, kommt als eine Meldung, sobald die Läufe fertig sind, spätestens nach einer Stunde. Ist ein Server nicht erreichbar, gilt das auch für die Backups, die danach an ihm scheitern.
- Dasselbe Problem kommt höchstens einmal am Tag wieder, dann „Läuft wieder“.
- Ein Backup ist überfällig, wenn es 3 Stunden nach der geplanten Zeit fehlt.
- Lässt sich eine Meldung nicht zustellen, versucht es die App 12 Stunden lang weiter und zeigt den Fehler beim Kanal.
- Steht das NAS oder die App, meldet sich niemand. Dagegen hilft eine tägliche Zusammenfassung: Bleibt sie aus, stimmt etwas nicht.

## Gut zu wissen

- Die Aufbewahrung räumt nur Backups auf, die der Zeitplan selbst gemacht hat. Backups von Hand und vor einem Restore bleiben, bis sie jemand löscht.
- Was am Server gelöscht wurde, bleibt unter „Quellen“ mit dem Hinweis „nicht mehr am Server“, samt seinen Backups. Der Papierkorb in der Zeile entfernt beides.
- Beim Überschreiben einer Datenbank geht verloren, was zwischen ihrer Sicherung und dem Umschalten geschrieben wurde. Die Anwendung am besten vorher anhalten. Auf dem Server braucht es kurz Platz für beide Stände.
- Der Verlauf und die Zahlen der Berichte bleiben ein Jahr. Was davor war, steht nur noch in den Backups selbst.
- Während eines Backups warten Änderungen am Schema der Datenbank, normales Lesen und Schreiben nicht.
- **Passwort vergessen:** im Ordner `/data` eine leere Datei `reset-password` anlegen und den Container neu starten.
