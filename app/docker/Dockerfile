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

FROM mcr.microsoft.com/dotnet/sdk:11.0.101 AS source
WORKDIR /src
COPY global.json Directory.Build.props Backupall.slnx ./
COPY app/Backupall/Backupall.csproj app/Backupall/
COPY tests/Backupall.Tests/Backupall.Tests.csproj tests/Backupall.Tests/
RUN dotnet restore Backupall.slnx
COPY app/Backupall/ app/Backupall/

FROM source AS test-build
COPY tests/ tests/
RUN dotnet build tests/Backupall.Tests -c Release --no-restore -o /tests

# The tests start PostgreSQL servers of every version, which only this image has:
#   docker run --rm backupall:test
FROM tools AS test
COPY --from=test-build /tests /tests
USER $APP_UID
ENTRYPOINT ["dotnet", "/tests/Backupall.Tests.dll"]
