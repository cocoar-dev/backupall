#!/usr/bin/env bash
# Starts the image, a PostgreSQL and an S3 server, and goes through the app in a browser.
#   tests/e2e.sh [image]
set -euo pipefail
cd "$(dirname "$0")/.."
image=${1:-backupall:local}
name=backupall-e2e-$$
clean() {
  docker rm -f -v "$name-app" "$name-pg" "$name-s3" >/dev/null 2>&1 || true
  docker network rm "$name" >/dev/null 2>&1 || true
}
trap clean EXIT

docker network create "$name" >/dev/null
docker run -d --name "$name-pg" --network "$name" --network-alias quelle -e POSTGRES_PASSWORD=geheim postgres:18.7 >/dev/null
docker run -d --name "$name-app" --network "$name" -p 127.0.0.1::8080 -e PUID=1000 -e PGID=1000 -v /data -v /work --tmpfs /backups:uid=1000,gid=1000 "$image" >/dev/null
docker run -d --name "$name-s3" --network "$name" --network-alias ablage -e AWS_ACCESS_KEY_ID=schluessel -e AWS_SECRET_ACCESS_KEY=geheim chrislusf/seaweedfs:4.22 mini -dir=/data >/dev/null
until docker exec "$name-pg" psql -h 127.0.0.1 -U postgres -c 'select 1' >/dev/null 2>&1; do sleep 0.3; done
for database in modgud_kunde1 modgud_system modgud_test shelf; do
  docker exec "$name-pg" psql -q -U postgres -c "create database $database"
  docker exec "$name-pg" psql -q -U postgres -d "$database" -c "create table t as select i, md5(i::text) from generate_series(1, 20000) i"
done
until docker exec "$name-s3" wget -q -O /dev/null http://127.0.0.1:8888/ 2>/dev/null; do sleep 0.3; done
echo 's3.bucket.create -name bilder' | docker exec -i "$name-s3" weed shell >/dev/null
for file in logo.svg fotos/2026/berg.jpg fotos/2026/see.jpg "fotos/Übersicht 1.txt"; do
  docker exec "$name-s3" sh -c 'printf "Inhalt von %s" "$1" >/tmp/f && mkdir -p "/tmp/up/$(dirname "$1")" && mv /tmp/f "/tmp/up/$1"' - "$file"
done
docker exec "$name-s3" sh -c 'cd /tmp/up && weed filer.copy ./* http://127.0.0.1:8888/buckets/bilder/' >/dev/null 2>&1
port=$(docker port "$name-app" 8080 | head -1 | sed 's/.*://')
until curl -fs "http://127.0.0.1:$port/health" >/dev/null; do
  docker inspect -f '{{.State.Running}}' "$name-app" | grep -q true || { docker logs "$name-app"; exit 1; }
  sleep 0.3
done
# Nobody gets anything without signing in.
[[ $(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:$port/api/overview") == 401 ]]
if ! (cd app/ui && BACKUPALL_URL="http://nas.test:$port" pnpm exec playwright test); then
  docker logs "$name-app" 2>&1 | tail -40
  exit 1
fi
