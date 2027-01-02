# backupall

Sichert PostgreSQL-Datenbanken und die Dateien von S3-Speichern und spielt sie wieder ein. Man richtet nur den Server ein: Datenbanken und Buckets findet die App selbst, und Regeln wie `shop_*` nehmen auch künftige mit.

- **Nach Zeitplan sichern**, mit einer Aufbewahrung, die alte Backups erst nach einem neuen, gelungenen entfernt
- **Verschlüsselt ablegen**, in einfachen Ordnern, die sich auch ohne die App einspielen lassen
- **Prüfen**: Jedes Backup wird zurückgelesen, auf Wunsch auch probeweise eingespielt
- **Melden**, wenn ein Backup scheitert oder ausbleibt: über Home Assistant, E-Mail oder einen Webhook
- **Überblicken**: was gesichert ist und was nicht, dazu Berichte über Speicher, Dauer und Erfolg
- **Wiederherstellen**: Eine Datenbank bleibt unberührt, bis die neue vollständig ist, oder es gibt den Dump als Datei. Dateien eines Buckets lassen sich einzeln herunterladen oder in den Bucket zurücklegen

Von einem Bucket wird nur kopiert, was neu oder geändert ist, und trotzdem ist jeder Stand vollständig. Alles läuft in einem Container, auch die Werkzeuge von PostgreSQL 17, 18 und 19.

## Starten

Braucht Docker mit Compose. Die Images der Releases liegen unter `ghcr.io/cocoar-dev/backupall`: `latest` ist das neueste Release, `staging` die neueste Vorabversion.

1. [compose.yaml](compose.yaml) in einen Ordner legen, dazu zwei Ordner für die Daten der App und für die Backups:

   ```bash
   mkdir -m 700 data backups
   ```

2. Daneben eine Datei `.env` anlegen. `id` zeigt die Nummern des Benutzers, dem die Ordner gehören. `root` geht nicht.

   ```bash
   PUID=1000
   PGID=1000
   PORT=8080
   DATA_FOLDER=./data
   BACKUP_FOLDER=./backups
   ```

3. Starten:

   ```bash
   docker compose up -d
   ```

4. `http://localhost:8080` öffnen, ein Passwort wählen und **den Schlüssel der Backups an einem anderen Ort aufheben**. Ohne ihn sind sie nicht lesbar.

Die App spricht nur HTTP und gehört nicht ins Internet.

## Dokumentation

- [Betrieb](docs/betrieb.md): Installation auf dem NAS, Aktualisieren, was mitgesichert werden muss
- [Notfall](docs/notfall.md): ein Backup ohne die App einspielen

## Entwickeln

Braucht Docker, .NET 11, Node 22 mit pnpm, `shellcheck` und `actionlint`.

| Befehl | Zweck |
| --- | --- |
| `./check` | Alle Prüfungen, auch gegen echte PostgreSQL-Server 17, 18 und 19 und ein echtes SeaweedFS, und einmal durch die App im Browser |
| `./check ui` | Nur ein Teil: `scripts`, `audit`, `dotnet`, `ui` oder `image` |
| `docker build -f app/docker/Dockerfile -t backupall:local .` | Image bauen |
| `cd app/ui && pnpm dev` | Oberfläche allein, mit `BACKUPALL_URL` als Adresse einer laufenden App |

## Lizenz

Copyright © 2026 COCOAR e.U. Alle Rechte vorbehalten. Das ist keine Open-Source-Software, und wer sie nutzen will, braucht eine Erlaubnis: siehe [LICENSE](LICENSE).
