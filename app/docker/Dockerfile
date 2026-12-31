# The one container of backupall. The context is the root of the repository:
#   docker build -f app/docker/Dockerfile -t backupall:local .

# Every supported major version of PostgreSQL, as server too: a trial restore starts one of them.
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS tools
RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates postgresql-common locales tzdata age \
 && sed -i 's/^#\?create_main_cluster.*/create_main_cluster = false/' /etc/postgresql-common/createcluster.conf \
 && /usr/share/postgresql-common/pgdg/apt.postgresql.org.sh -y \
 && for v in 17 18 19; do packages="$packages postgresql-$v postgresql-$v-pgvector postgresql-$v-postgis-3"; done \
 && apt-get install -y --no-install-recommends $packages \
 && locale-gen en_US.UTF-8 de_AT.UTF-8 de_DE.UTF-8 \
 && rm -rf /var/lib/apt/lists/*

# What is built here runs on every architecture, so it is built on the one of the computer.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0.101 AS source
WORKDIR /src
COPY global.json Directory.Build.props Backupall.slnx ./
COPY app/Backupall/Backupall.csproj app/Backupall/
COPY tests/Backupall.Tests/Backupall.Tests.csproj tests/Backupall.Tests/
RUN dotnet restore Backupall.slnx
COPY app/Backupall/ app/Backupall/

FROM source AS test-build
COPY tests/ tests/
RUN dotnet build tests/Backupall.Tests -c Release --no-restore -o /tests

# The tests start PostgreSQL servers of every version, which only this image has, and an S3 server:
#   docker run --rm backupall:test
FROM tools AS test
COPY --from=test-build /tests /tests
# An S3 server for the tests of buckets, and what docs/notfall.md needs.
COPY --from=chrislusf/seaweedfs:4.22 /usr/bin/weed /usr/bin/weed
RUN apt-get update && apt-get install -y --no-install-recommends jq && rm -rf /var/lib/apt/lists/*
USER $APP_UID
ENTRYPOINT ["dotnet", "/tests/Backupall.Tests.dll"]

FROM --platform=$BUILDPLATFORM node:22-slim AS ui
ENV CI=true
RUN corepack enable
WORKDIR /src
COPY app/ui/package.json app/ui/pnpm-lock.yaml ./
RUN pnpm install --frozen-lockfile
COPY app/ui/ ./
RUN pnpm build

FROM source AS platform
ARG VERSION=0.0.0
RUN dotnet publish app/Backupall -c Release --no-restore -o /out -p:Version=$VERSION

FROM tools
LABEL org.opencontainers.image.title="backupall" org.opencontainers.image.description="Backs up and restores PostgreSQL databases and S3 buckets"
WORKDIR /app
COPY --from=platform /out ./
COPY --from=ui /src/dist ./wwwroot/
COPY app/docker/entrypoint.sh /entrypoint.sh
ENV ASPNETCORE_ENVIRONMENT=Production ASPNETCORE_HTTP_PORTS=8080 PUID=1654 PGID=1654
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --start-interval=1s --retries=3 \
  CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/8080 && printf 'GET /health HTTP/1.0\\r\\n\\r\\n' >&3 && read -r _ status _ <&3 && [ \"$status\" = 200 ]"]
ENTRYPOINT ["/entrypoint.sh"]
